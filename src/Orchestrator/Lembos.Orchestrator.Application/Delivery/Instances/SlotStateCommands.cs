using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>
/// Stops new placements from landing in a slot. What is already deployed there keeps running and is kept current.
/// </summary>
/// <remarks>
/// <para>Returns the id of the slot's instance.</para>
/// An action on the slot's instance, which builds nothing. No version is published and no release starts. Cordoning a
/// slot during an incident is one action that takes effect at once.
/// </remarks>
/// <param name="Reason">Why, in a sentence that the audit log and the slot's page show. Optional.</param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record CordonSlotCommand(Guid Id, string SlotName, string? Reason = null)
    : ICommand<CordonSlotCommand>;

/// <summary>
/// Returns a cordoned or draining slot to schedulable: new placements may land again.
/// </summary>
/// <remarks>Returns the id of the slot's instance.</remarks>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record UncordonSlotCommand(Guid Id, string SlotName)
    : ICommand<UncordonSlotCommand>;

/// <summary>
/// Empties a slot. A drain workflow waits for what is deployed there to leave. Then, unless the slot is kept, the
/// workflow tears the slot down (ADR012).
/// </summary>
/// <remarks>
/// <para>Returns the id of the drain workflow.</para>
/// Draining moves nothing for the owners of what is deployed there. It takes the slot out of every rollout and plan,
/// refuses a release of any spec version that still names the slot, and reports what is deployed there through its
/// drain plan. The drain holds the slot while it waits, so no other work runs there. When the command is sent again
/// while the drain waits, it only sets or moves the deadline. When a slot was drained and kept, and the command is sent
/// again without keeping it, the slot is torn down.
/// </remarks>
/// <param name="Deadline">
/// When the slot is meant to be empty. It is a note to the owners of what is deployed there, never a trigger. After the
/// deadline the platform removes nothing. The drain reads as overdue, and the owners are told.
/// </param>
/// <param name="Reason">Why, in a sentence that the audit log and the slot's page show. Optional.</param>
/// <param name="KeepSlot">
/// Whether the slot is kept once it is empty: it stays drained, and nothing is destroyed. By default it is torn down.
/// </param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record DrainSlotCommand(
    Guid Id, string SlotName, DateTimeOffset? Deadline = null, string? Reason = null, bool KeepSlot = false)
    : ICommand<DrainSlotCommand>;

internal static class SlotStateChanges
{
    /// <summary>
    /// The instance of the slot the environment's version in force declares, reached through its environment.
    /// </summary>
    internal static async ValueTask<SlotInstance> LoadAsync(
        IEnvironmentRepository environments,
        IEnvironmentInstanceRepository instances,
        IOwnershipGuard ownership,
        Guid environmentId,
        string slotName,
        CancellationToken ct)
    {
        var environment = await EnvironmentHandlers.LoadAsync(environments, ownership, environmentId, ct);
        var name = SlotDefinition.NormaliseName(slotName);

        if (environment.EffectiveVersion?.FindSlot(name) is null)
            throw new OrchestratorDomainException($"'{environment.Name}' declares no slot '{name}'.");

        return await instances.GetForSlotAsync(environment.Id, name, ct)
            ?? throw new OrchestratorDomainException(
                $"Slot '{name}' of '{environment.Name}' has not been realised yet, so there is nothing to mark.");
    }

    /// <summary>
    /// Makes sure that taking <paramref name="slot"/> out of service leaves somewhere new work can land. That is
    /// another slot of the environment that is still declared, live or pending, and schedulable.
    /// </summary>
    /// <remarks>
    /// An environment with no schedulable slot would be valid but could receive nothing. It would look available until
    /// something is refused. Taking the last slot out of service is archiving the environment, and must be asked for as
    /// that.
    /// </remarks>
    internal static async ValueTask EnsureSomethingCanLandAsync(
        IEnvironmentRepository environments,
        IEnvironmentInstanceRepository instances,
        SlotInstance slot,
        CancellationToken ct)
    {
        var environment = await environments.GetAsync(slot.EnvironmentRef.Id, ct);
        var declared = environment?.EffectiveVersion?.Slots.Select(candidate => candidate.Name).ToHashSet(StringComparer.Ordinal)
                       ?? [];

        var elsewhere = (await instances.GetForEnvironmentAsync(slot.EnvironmentRef.Id, ct))
            .Any(other => other.Id != slot.Id
                          && declared.Contains(other.SlotName)
                          && other.Lifecycle is InstanceLifecycle.Pending or InstanceLifecycle.Live
                          && other.IsSchedulable);

        if (!elsewhere)
        {
            throw new OrchestratorDomainException(
                $"Every other slot of '{environment?.Name}' is cordoned, draining or gone, so nothing could be placed "
                + "there. Keep at least one slot schedulable, or archive the environment instead.");
        }
    }
}

internal sealed class CordonSlotCommandHandler(
    IEnvironmentRepository environments,
    IEnvironmentInstanceRepository instances,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CordonSlotCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(CordonSlotCommand request, CancellationToken cancellationToken)
    {
        var slot = await SlotStateChanges.LoadAsync(
            environments, instances, ownership, request.Id, request.SlotName, cancellationToken);

        if (slot.IsSchedulable)
            await SlotStateChanges.EnsureSomethingCanLandAsync(environments, instances, slot, cancellationToken);

        slot.Cordon(request.Reason, principal.PrincipalId);
        instances.Update(slot);
        return slot.Id;
    }
}

internal sealed class UncordonSlotCommandHandler(
    IEnvironmentRepository environments,
    IEnvironmentInstanceRepository instances,
    IGroupExecutionReader executions,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<UncordonSlotCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(UncordonSlotCommand request, CancellationToken cancellationToken)
    {
        var slot = await SlotStateChanges.LoadAsync(
            environments, instances, ownership, request.Id, request.SlotName, cancellationToken);

        // A drain still waiting, or tearing the slot down, is the way it goes on: cancelling it is the way back, and once
        // the destroy starts there is none.
        switch (await SlotTeardown.FindDrainAsync(executions, slot.Id, cancellationToken))
        {
            case { GroupType: StepGroupType.Drain }:
                throw new OrchestratorDomainException(
                    $"Slot '{slot.SlotName}' is draining. Cancel the drain to keep the slot.");
            case not null:
                throw new OrchestratorDomainException(
                    $"Slot '{slot.SlotName}' is being torn down. Cancel the teardown before its destroy starts to keep the slot.");
        }

        slot.Uncordon(principal.PrincipalId);
        instances.Update(slot);
        return slot.Id;
    }
}

internal sealed class DrainSlotCommandHandler(
    IEnvironmentRepository environments,
    IEnvironmentInstanceRepository instances,
    IGroupExecutionRepository executions,
    InstanceWorkflowStarter starter,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership,
    TimeProvider clock) : IRequestHandler<DrainSlotCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(DrainSlotCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        // A deadline already behind us would mark a slot overdue from its first second, which tells the owners nothing
        // about when they were meant to be gone.
        if (request.Deadline is { } deadline && deadline <= clock.GetUtcNow())
            throw new OrchestratorDomainException("A drain's deadline is ahead of now, or left out.");

        var slot = await SlotStateChanges.LoadAsync(
            environments, instances, ownership, request.Id, request.SlotName, cancellationToken);

        // Drained again while its drain waits: the deadline moves, and the drain says so the next time it looks.
        if (await executions.FindHolderAsync(slot.Id, cancellationToken) is { GroupType: StepGroupType.Drain } waiting)
        {
            slot.Drain(request.Deadline, request.Reason ?? slot.StateReason, actorId);
            instances.Update(slot);
            return waiting.WorkflowId;
        }

        if (slot.IsSchedulable)
            await SlotStateChanges.EnsureSomethingCanLandAsync(environments, instances, slot, cancellationToken);

        var environment = await environments.GetAsync(slot.EnvironmentRef.Id, cancellationToken)
            ?? throw new NotFoundException("Environment", slot.EnvironmentRef.Id);

        if (await starter.RefusalAtAsync(slot.Id, $"'{environment.Name}/{slot.SlotName}'", cancellationToken)
            is { } busy)
        {
            throw new OrchestratorDomainException(busy);
        }

        var (drain, level) = SlotTeardown.GroupsFor(slot, environment, request.KeepSlot);
        var workflow = await starter.MakeApplyAsync(
            DrainWorkflow.For(environment.ToRef(), drain, level, actorId), actorId, cancellationToken);

        slot.Drain(request.Deadline, request.Reason, actorId);
        instances.Update(slot);

        return workflow.Id;
    }
}
