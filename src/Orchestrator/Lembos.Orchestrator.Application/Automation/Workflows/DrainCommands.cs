using DispatchR;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Execution;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// What emptying a slot, and tearing it down, is made of (ADR012). A drain waits for the slot to empty. Then, unless
/// the slot is kept, the teardown of the slot's own level follows. For a slot with no level of its own, the drain ends
/// the slot itself.
/// </summary>
internal static class SlotTeardown
{
    /// <summary>
    /// The drain of <paramref name="slot"/>, and after it the teardown of its slot level, where the slot is torn down.
    /// </summary>
    /// <param name="keep">
    /// Whether the slot is kept once it is empty: nothing is destroyed and the slot is not ended.
    /// </param>
    internal static (DrainStepGroup Drain, TeardownStepGroup? Level) GroupsFor(SlotInstance slot, Environment environment, bool keep)
    {
        var standing = keep ? null : slot.Deployment;
        var drain = new DrainStepGroup(slot.ToRef(), slot.SlotName, endsSlot: !keep && standing is null);

        if (standing is null)
            return (drain, null);

        var level = new TeardownStepGroup(
            InstanceType.Slot,
            slot.ToRef(),
            environment.ToRef(),
            slot.SlotName,
            standing.ToolType,
            standing.BlueprintVersionRef,
            standing.EnvironmentVersionRef,
            specVersionRef: null,
            after: [drain.Key]);

        return (drain, level);
    }

    /// <summary>
    /// Ends a slot once nothing it built is left: what stood ends as decommissioned, the slot reads as terminated, and
    /// the targets its level generated are removed.
    /// </summary>
    internal static async ValueTask EndAsync(
        SlotInstance slot,
        EntityRef endedBy,
        IEnvironmentInstanceRepository instances,
        IExecutionTargetRepository targets,
        Guid? byId,
        CancellationToken ct)
    {
        slot.Decommission(endedBy, DateTimeOffset.UtcNow, byId);
        slot.StartTerminating(byId);
        slot.CompleteTermination(byId);
        instances.Update(slot);

        await GeneratedTargetResolver.RemoveForSlotAsync(slot.EnvironmentRef.Id, slot.SlotName, targets, byId, ct);
    }

    /// <summary>Ends the foundation once it is destroyed, with the targets it generated.</summary>
    internal static async ValueTask EndFoundationAsync(
        FoundationInstance foundation,
        EntityRef endedBy,
        IEnvironmentInstanceRepository instances,
        IExecutionTargetRepository targets,
        Guid? byId,
        CancellationToken ct)
    {
        foundation.Decommission(endedBy, DateTimeOffset.UtcNow, byId);
        foundation.StartTerminating(byId);
        foundation.CompleteTermination(byId);
        instances.Update(foundation);

        await GeneratedTargetResolver.RemoveForFoundationAsync(foundation.EnvironmentRef.Id, targets, byId, ct);
    }

    /// <summary>
    /// How many placements still stand in a slot: every placement not yet terminated, including one being torn down.
    /// </summary>
    internal static async ValueTask<int> StandingInAsync(
        SlotInstance slot, IWorkloadInstanceReader workloadInstances, CancellationToken ct) =>
        (await workloadInstances.GetByEnvironmentInstanceAsync(slot.Id, ct))
        .Count(placement => placement.Lifecycle is not InstanceLifecycle.Terminated);

    /// <summary>
    /// The group emptying a slot, or tearing it down after it was emptied. Null where no group does.
    /// </summary>
    /// <remarks>
    /// Any instance group holds the slot while it works, so the holder alone does not show that the slot is draining. A
    /// plan of an environment draft holds it too.
    /// </remarks>
    internal static async ValueTask<GroupExecution?> FindDrainAsync(
        IGroupExecutionReader executions, Guid slotId, CancellationToken ct)
    {
        var holder = await executions.FindHolderAsync(slotId, ct);
        return holder?.GroupType is Core.Automation.StepGroupType.Drain or Core.Automation.StepGroupType.Teardown
            ? holder
            : null;
    }
}

/// <summary>
/// Looks at a drain's slot, and passes its <c>empty</c> step once nothing stands there. Until then, the step says how
/// many placements are left and when the slot was meant to be empty. A drain that ends a slot with no level of its own
/// ends the slot here, as its next step.
/// </summary>
/// <remarks>
/// It is sent when the drain is reached, and whenever a placement leaves its slot. For a drain whose step has already
/// passed, it changes nothing. So a placement that leaves twice, or two placements that leave together, do no harm.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
internal sealed record PassEmptyCommand(Guid GroupExecutionId) : ICommand<PassEmptyCommand>;

internal sealed class PassEmptyCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    IEnvironmentInstanceRepository instances,
    IWorkloadInstanceReader workloadInstances,
    IExecutionTargetRepository targets,
    ICurrentPrincipal principal) : IRequestHandler<PassEmptyCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(PassEmptyCommand request, CancellationToken cancellationToken)
    {
        var execution = await executions.GetAsync(request.GroupExecutionId, cancellationToken)
            ?? throw new NotFoundException("GroupExecution", request.GroupExecutionId);
        var by = principal.PrincipalId;

        if (!execution.IsReached || execution.FindStep(InstanceWorkflow.Keys.Empty) is not { IsEnded: false })
            return execution.Id;

        var workflow = await workflows.GetAsync(execution.WorkflowId, cancellationToken)
            ?? throw new NotFoundException("Workflow", execution.WorkflowId);

        if (workflow.FindGroup(execution.GroupKey) is not DrainStepGroup drain
            || await instances.GetAsync(drain.SlotRef.Id, cancellationToken) is not { } slot)
        {
            return execution.Id;
        }

        var standing = await SlotTeardown.StandingInAsync(slot, workloadInstances, cancellationToken);
        var report = new AwaitEmptyReport(slot.DrainingUntil, standing);

        if (standing > 0)
        {
            execution.WaitStep(
                InstanceWorkflow.Keys.Empty,
                $"{standing} placement{(standing == 1 ? " still stands" : "s still stand")} in slot '{slot.SlotName}'.",
                by,
                report);
            return execution.Id;
        }

        execution.CompleteStep(InstanceWorkflow.Keys.Empty, report, by);

        // A slot torn down with no level of its own has nothing to destroy: the drain ends it.
        if (drain.EndsSlot)
        {
            await SlotTeardown.EndAsync(
                slot, EntityRef.To(AutomationEntityTypes.GroupExecution, execution.Id), instances, targets, by, cancellationToken);
            execution.CompleteStep(InstanceWorkflow.Keys.Decommission, new DecommissionReport(0), by);
        }

        return execution.Id;
    }
}

/// <summary>Looks at a drain as it is reached: its slot may be empty already.</summary>
internal sealed class PassEmptyTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.PassEmpty;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        acting.TurnOn();

        await mediator.Send(new PassEmptyCommand(((PassEmptyRequest)argument).GroupExecutionId), cancellationToken);
    }
}

/// <summary>
/// Looks at the drain that holds a slot a placement has just left, if one does: it may be empty now.
/// </summary>
/// <remarks>
/// This service handles the trigger itself, as it does a release's progress, because the work is this service reading
/// its own state and deciding. It is sent for every placement that leaves a slot. When nothing drains that slot, the
/// trigger looks and does nothing.
/// </remarks>
internal sealed class SlotEmptiedTrigger(
    IMediator mediator,
    IEnvironmentInstanceReader instances,
    IGroupExecutionReader executions,
    ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.SlotEmptied;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        var request = (SlotEmptiedRequest)argument;

        if (await instances.GetForSlotAsync(request.EnvironmentId, request.SlotName, cancellationToken) is not { } slot
            || await executions.FindHolderAsync(slot.Id, cancellationToken) is not { GroupType: Core.Automation.StepGroupType.Drain } drain)
        {
            return;
        }

        acting.TurnOn();

        await mediator.Send(new PassEmptyCommand(drain.Id), cancellationToken);
    }
}

/// <summary>
/// Tells the owners of what still stands in a slot that its drain's deadline has passed. Nothing is removed: the
/// deadline is their notice.
/// </summary>
/// <remarks>
/// It is sent for the deadline that a drain set, and it runs once that deadline passes. When the drain's deadline has
/// moved, or the slot is no longer draining, the command changes nothing.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
internal sealed record MarkDrainOverdueCommand(Guid SlotInstanceId, DateTimeOffset Deadline) : ICommand<MarkDrainOverdueCommand>;

internal sealed class MarkDrainOverdueCommandHandler(
    IEnvironmentInstanceReader instances,
    IWorkloadInstanceRepository workloadInstances,
    TimeProvider clock) : IRequestHandler<MarkDrainOverdueCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(MarkDrainOverdueCommand request, CancellationToken cancellationToken)
    {
        if (await instances.GetAsync(request.SlotInstanceId, cancellationToken) is not
            { State: SlotState.Draining, DrainingUntil: { } deadline } slot
            || deadline != request.Deadline
            || clock.GetUtcNow() < deadline)
        {
            return request.SlotInstanceId;
        }

        foreach (var placement in (await workloadInstances.GetByEnvironmentInstanceAsync(slot.Id, cancellationToken))
                     .Where(placement => placement.Lifecycle is not InstanceLifecycle.Terminated))
        {
            placement.MarkDrainOverdue(deadline);
            workloadInstances.Update(placement);
        }

        return slot.Id;
    }
}

/// <summary>Tells the owners of what still stands in a draining slot, once its deadline has passed.</summary>
internal sealed class DrainOverdueTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.DrainOverdue;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        var request = (DrainOverdueRequest)argument;

        acting.TurnOn();

        await mediator.Send(new MarkDrainOverdueCommand(request.SlotInstanceId, request.Deadline), cancellationToken);
    }
}

/// <summary>
/// Tears an environment down. It makes a teardown workflow that drains every slot, tears down each slot's own level
/// once the slot is empty, and then tears down the foundation they all stand on.
/// <para>Returns the id of the workflow.</para>
/// </summary>
/// <remarks>
/// <b>It waits for the slots to empty</b> rather than refusing while something stands in one. With the request, every
/// slot starts to drain, so nothing new lands and nothing is rolled out. The owners of what stands there move it or
/// tear it down. Nothing is destroyed for them. Decommission policy is judged now, once, as for any teardown (ADR006).
/// </remarks>
/// <param name="Reason">
/// Why the environment is torn down, in a sentence that the workflow and the audit log keep.
/// </param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsArchive)]
public sealed record TearDownEnvironmentCommand(Guid Id, string Reason) : ICommand<TearDownEnvironmentCommand>;

internal sealed class TearDownEnvironmentCommandHandler(
    IEnvironmentRepository environments,
    IEnvironmentInstanceRepository instances,
    InstanceWorkflowStarter starter,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<TearDownEnvironmentCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(TearDownEnvironmentCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var environment = await EnvironmentHandlers.LoadAsync(environments, ownership, request.Id, cancellationToken);

        var slots = (await instances.GetForEnvironmentAsync(environment.Id, cancellationToken))
            .Where(slot => slot.Lifecycle is not InstanceLifecycle.Terminated)
            .ToList();
        var foundation = await instances.GetFoundationAsync(environment.Id, cancellationToken);

        if (EnvironmentTeardown.Refusal(environment.Name.ToString(), slots.Select(slot => slot.Lifecycle), foundation?.Deployment is not null)
            is { } refusal)
        {
            throw new OrchestratorDomainException(refusal);
        }

        List<StepGroup> groups = [];

        foreach (var slot in slots)
        {
            if (await starter.RefusalAtAsync(slot.Id, $"'{environment.Name}/{slot.SlotName}'", cancellationToken)
                is { } busy)
            {
                throw new OrchestratorDomainException(busy);
            }

            var (drain, level) = SlotTeardown.GroupsFor(slot, environment, keep: false);
            groups.Add(drain);

            if (level is not null)
                groups.Add(level);
        }

        // The foundation last: every slot stands on it, so it waits for every slot's own groups.
        if (foundation?.Deployment is { } landingZone)
        {
            if (await starter.RefusalAtAsync(
                    foundation.Id, $"the foundation of '{environment.Name}'", cancellationToken) is { } busy)
            {
                throw new OrchestratorDomainException(busy);
            }

            groups.Add(new TeardownStepGroup(
                InstanceType.Foundation,
                foundation.ToRef(),
                environment.ToRef(),
                slots.FirstOrDefault()?.SlotName ?? SlotDefinitionName,
                landingZone.ToolType,
                landingZone.BlueprintVersionRef,
                landingZone.EnvironmentVersionRef,
                specVersionRef: null,
                after: [.. groups.Select(group => group.Key)]));
        }

        var workflow = await starter.MakeApplyAsync(
            TeardownWorkflow.For(environment.ToRef(), groups, request.Reason, actorId), actorId, cancellationToken);

        foreach (var slot in slots.Where(slot => slot.State != SlotState.Draining))
        {
            slot.Drain(until: null, workflow.Reason, actorId);
            instances.Update(slot);
        }

        return workflow.Id;
    }

    /// <summary>
    /// The slot a foundation's teardown names when no slot is left: the one an undivided environment has.
    /// </summary>
    private const string SlotDefinitionName = Domain.Aggregates.Delivery.Environments.SlotDefinition.DefaultSlotName;
}
