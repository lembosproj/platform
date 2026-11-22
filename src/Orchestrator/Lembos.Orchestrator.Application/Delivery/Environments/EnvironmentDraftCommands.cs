using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

// An environment version drafted and edited section by section where it is read, as a blueprint version is
// (ADR017). Each command saves one section and returns the version's id; publishing, discarding and the checks
// that span sections stay in EnvironmentVersionCommands.

/// <summary>
/// Starts a draft that is built from an environment blueprint version and runs on a target. The draft starts empty, or
/// with everything that another version declares. Returns the draft's id.
/// </summary>
/// <param name="BlueprintVersionId">
/// The environment blueprint version that the draft is built from. It is asked for here, so that every version has
/// one. When the draft starts from another version, this replaces that version's blueprint version and keeps its
/// values.
/// </param>
/// <param name="TargetId">
/// The draft's home: the execution target that the tool of its own provisions works against. It is asked for here, so
/// that every version has one. When the draft starts from another version, this replaces that version's home and keeps
/// the rest of its targets.
/// </param>
/// <param name="CopyFromVersionId">The version to start from. Null starts empty.</param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record StartEnvironmentDraftCommand(
    Guid Id,
    string VersionTag,
    Guid BlueprintVersionId,
    Guid TargetId,
    Guid? CopyFromVersionId = null,
    string? Description = null) : ICommand<StartEnvironmentDraftCommand>;

internal sealed class StartEnvironmentDraftCommandHandler(
    IEnvironmentRepository repository,
    IExecutionTargetReader targets,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<StartEnvironmentDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(StartEnvironmentDraftCommand request, CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(repository, ownership, request.Id, cancellationToken);

        if (request.CopyFromVersionId is { } seedId && environment.FindVersion(seedId) is null)
            throw new NotFoundException("Environment Version", seedId);

        var version = environment.StartDraftVersion(
            request.VersionTag,
            EnvironmentHandlers.ToBlueprintVersionRef(request.BlueprintVersionId),
            await EnvironmentTargetEntries.ToEntryAsync(new TargetEntryDto(request.TargetId), targets, cancellationToken),
            request.CopyFromVersionId,
            request.Description,
            principal.RequirePrincipalId());

        repository.Update(environment);
        return version.Id;
    }
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record RenameEnvironmentDraftCommand(
    Guid Id,
    Guid VersionId,
    string VersionTag,
    long? ExpectedConcurrencyToken = null) : ICommand<RenameEnvironmentDraftCommand>, IExpectsConcurrencyToken;

internal sealed class RenameEnvironmentDraftCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RenameEnvironmentDraftCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(RenameEnvironmentDraftCommand request, CancellationToken cancellationToken) =>
        EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.RenameDraftVersion(request.VersionId, request.VersionTag, actorId),
            cancellationToken);
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record SetEnvironmentDraftNotesCommand(
    Guid Id,
    Guid VersionId,
    string? Description,
    long? ExpectedConcurrencyToken = null) : ICommand<SetEnvironmentDraftNotesCommand>, IExpectsConcurrencyToken;

internal sealed class SetEnvironmentDraftNotesCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetEnvironmentDraftNotesCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetEnvironmentDraftNotesCommand request, CancellationToken cancellationToken) =>
        EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.UpdateDraftNotes(request.VersionId, request.Description, actorId),
            cancellationToken);
}

/// <summary>The environment blueprint version a draft is built from.</summary>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record SetEnvironmentDraftBlueprintVersionCommand(
    Guid Id,
    Guid VersionId,
    Guid BlueprintVersionId,
    long? ExpectedConcurrencyToken = null) : ICommand<SetEnvironmentDraftBlueprintVersionCommand>, IExpectsConcurrencyToken;

internal sealed class SetEnvironmentDraftBlueprintVersionCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetEnvironmentDraftBlueprintVersionCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetEnvironmentDraftBlueprintVersionCommand request, CancellationToken cancellationToken) =>
        EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.SetDraftBlueprintVersion(
                request.VersionId, EnvironmentHandlers.ToBlueprintVersionRef(request.BlueprintVersionId), actorId),
            cancellationToken);
}

/// <summary>
/// What every target a draft names must advertise, and whether its slots may name targets of their own.
/// </summary>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record SetEnvironmentDraftHostingCommand(
    Guid Id,
    Guid VersionId,
    IReadOnlyList<string>? RequiredCapabilities = null,
    bool AllowsCrossTargetSlots = false,
    long? ExpectedConcurrencyToken = null) : ICommand<SetEnvironmentDraftHostingCommand>, IExpectsConcurrencyToken;

internal sealed class SetEnvironmentDraftHostingCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetEnvironmentDraftHostingCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetEnvironmentDraftHostingCommand request, CancellationToken cancellationToken) =>
        EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.SetDraftHosting(
                request.VersionId,
                request.RequiredCapabilities,
                request.AllowsCrossTargetSlots,
                actorId),
            cancellationToken);
}

/// <summary>
/// Names an execution target on a draft, or replaces the one under <paramref name="Replacing"/>. A target given as the
/// home takes the place of the home (ADR011).
/// </summary>
/// <param name="Replacing">
/// The key of the target that this replaces, for example <c>aws</c> or <c>aws.network</c>. Null adds a target.
/// </param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record SetEnvironmentDraftTargetCommand(
    Guid Id,
    Guid VersionId,
    TargetEntryDto Target,
    string? Replacing = null,
    long? ExpectedConcurrencyToken = null) : ICommand<SetEnvironmentDraftTargetCommand>, IExpectsConcurrencyToken;

internal sealed class SetEnvironmentDraftTargetCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    IExecutionTargetReader targets,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetEnvironmentDraftTargetCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetEnvironmentDraftTargetCommand request, CancellationToken cancellationToken)
    {
        var replacing = request.Replacing is { } written ? TargetKey.Parse(written) : (TargetKey?)null;
        var target = await EnvironmentTargetEntries.ToEntryAsync(request.Target, targets, cancellationToken);

        return await EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.SetDraftTarget(request.VersionId, replacing, target, actorId),
            cancellationToken);
    }
}

/// <param name="Key">The key of the target to stop naming, for example <c>aws.network</c>. Never the home's.</param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record RemoveEnvironmentDraftTargetCommand(
    Guid Id,
    Guid VersionId,
    string Key,
    long? ExpectedConcurrencyToken = null) : ICommand<RemoveEnvironmentDraftTargetCommand>, IExpectsConcurrencyToken;

internal sealed class RemoveEnvironmentDraftTargetCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RemoveEnvironmentDraftTargetCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(RemoveEnvironmentDraftTargetCommand request, CancellationToken cancellationToken)
    {
        var key = TargetKey.Parse(request.Key);

        return EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.RemoveDraftTarget(request.VersionId, key, actorId),
            cancellationToken);
    }
}

/// <summary>
/// Adds a slot to a draft, or replaces a whole slot. The slot is renamed when its new name differs from
/// <paramref name="Replacing"/>.
/// </summary>
/// <param name="Replacing">The name of the slot that this replaces. Null adds a slot.</param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record SetEnvironmentDraftSlotCommand(
    Guid Id,
    Guid VersionId,
    SlotDefinitionInput Slot,
    string? Replacing = null,
    long? ExpectedConcurrencyToken = null) : ICommand<SetEnvironmentDraftSlotCommand>, IExpectsConcurrencyToken;

internal sealed class SetEnvironmentDraftSlotCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    IExecutionTargetReader targets,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetEnvironmentDraftSlotCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(SetEnvironmentDraftSlotCommand request, CancellationToken cancellationToken)
    {
        var slot = await EnvironmentTargetEntries.ToSlotAsync(request.Slot, targets, cancellationToken);

        return await EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.SetDraftSlot(request.VersionId, request.Replacing, slot, actorId),
            cancellationToken);
    }
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record RemoveEnvironmentDraftSlotCommand(
    Guid Id,
    Guid VersionId,
    string Name,
    long? ExpectedConcurrencyToken = null) : ICommand<RemoveEnvironmentDraftSlotCommand>, IExpectsConcurrencyToken;

internal sealed class RemoveEnvironmentDraftSlotCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RemoveEnvironmentDraftSlotCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(RemoveEnvironmentDraftSlotCommand request, CancellationToken cancellationToken) =>
        EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.RemoveDraftSlot(request.VersionId, request.Name, actorId),
            cancellationToken);
}

/// <summary>Declares an output on a draft, or replaces the one of the same name.</summary>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record SetEnvironmentDraftOutputCommand(
    Guid Id,
    Guid VersionId,
    EnvironmentOutputDto Output,
    long? ExpectedConcurrencyToken = null) : ICommand<SetEnvironmentDraftOutputCommand>, IExpectsConcurrencyToken;

internal sealed class SetEnvironmentDraftOutputCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetEnvironmentDraftOutputCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetEnvironmentDraftOutputCommand request, CancellationToken cancellationToken) =>
        EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.SetDraftOutput(
                request.VersionId, EnvironmentHandlers.ToOutputs([request.Output]).Single(), actorId),
            cancellationToken);
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record RemoveEnvironmentDraftOutputCommand(
    Guid Id,
    Guid VersionId,
    string Name,
    long? ExpectedConcurrencyToken = null) : ICommand<RemoveEnvironmentDraftOutputCommand>, IExpectsConcurrencyToken;

internal sealed class RemoveEnvironmentDraftOutputCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<RemoveEnvironmentDraftOutputCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(RemoveEnvironmentDraftOutputCommand request, CancellationToken cancellationToken) =>
        EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.RemoveDraftOutput(request.VersionId, request.Name, actorId),
            cancellationToken);
}

/// <summary>Answers one of the foundation's inputs on a draft, replacing any earlier answer.</summary>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record SetEnvironmentDraftInputValueCommand(
    Guid Id,
    Guid VersionId,
    InputValueInput Value,
    long? ExpectedConcurrencyToken = null) : ICommand<SetEnvironmentDraftInputValueCommand>, IExpectsConcurrencyToken;

internal sealed class SetEnvironmentDraftInputValueCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetEnvironmentDraftInputValueCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetEnvironmentDraftInputValueCommand request, CancellationToken cancellationToken) =>
        EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.SetDraftInputValue(
                request.VersionId, ValueExpressionMapping.ToInputValue(request.Value), actorId),
            cancellationToken);
}

/// <summary>
/// Answers one of the foundation's inputs as a whole: the input and every part of it that is answered on its own, such
/// as a member or a list item's member. It replaces all earlier answers for the input. An empty list clears it.
/// </summary>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record SetEnvironmentDraftInputCommand(
    Guid Id,
    Guid VersionId,
    string InputName,
    IReadOnlyList<InputValueInput>? Values = null,
    long? ExpectedConcurrencyToken = null) : ICommand<SetEnvironmentDraftInputCommand>, IExpectsConcurrencyToken;

internal sealed class SetEnvironmentDraftInputCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetEnvironmentDraftInputCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetEnvironmentDraftInputCommand request, CancellationToken cancellationToken) =>
        EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.SetDraftInput(
                request.VersionId, request.InputName, SpecVersionInputMapping.ToInputValues(request.Values), actorId),
            cancellationToken);
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record ClearEnvironmentDraftInputValueCommand(
    Guid Id,
    Guid VersionId,
    string Name,
    long? ExpectedConcurrencyToken = null) : ICommand<ClearEnvironmentDraftInputValueCommand>, IExpectsConcurrencyToken;

internal sealed class ClearEnvironmentDraftInputValueCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<ClearEnvironmentDraftInputValueCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(ClearEnvironmentDraftInputValueCommand request, CancellationToken cancellationToken) =>
        EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.ClearDraftInputValue(request.VersionId, request.Name, actorId),
            cancellationToken);
}

/// <summary>One slot's place in a draft's rollout order: the slots it is rolled out after.</summary>
public sealed record SlotOrderInput(string SlotName, IReadOnlyList<string> DependsOn);

/// <summary>
/// Sets the whole order in which a release reaches a draft's slots: the slots that each slot depends on, in one change.
/// What one slot depends on is a decision about the others too. A slot that is left out depends on none, so slots run
/// in parallel unless they are ordered.
/// </summary>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record SetEnvironmentDraftSlotOrderCommand(
    Guid Id,
    Guid VersionId,
    IReadOnlyList<SlotOrderInput> Order,
    long? ExpectedConcurrencyToken = null) : ICommand<SetEnvironmentDraftSlotOrderCommand>, IExpectsConcurrencyToken;

internal sealed class SetEnvironmentDraftSlotOrderCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<SetEnvironmentDraftSlotOrderCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(SetEnvironmentDraftSlotOrderCommand request, CancellationToken cancellationToken)
    {
        if (request.Order.GroupBy(slot => slot.SlotName.Trim().ToLowerInvariant()).FirstOrDefault(group => group.Count() > 1) is { } twice)
            throw new OrchestratorDomainException($"Slot '{twice.Key}' is placed twice; give each slot what it depends on once.");

        return EnvironmentDrafts.AmendAsync(repository, workflows, principal, ownership, request.Id, request.VersionId,
            (environment, actorId) => environment.SetDraftSlotOrder(
                request.VersionId, request.Order.ToDictionary(slot => slot.SlotName, slot => slot.DependsOn), actorId),
            cancellationToken);
    }
}

internal static class EnvironmentDrafts
{
    /// <summary>Loads the environment, applies one section's change to the draft, and stores it.</summary>
    /// <remarks>
    /// A version id that names nothing gets NotFound, not a domain rejection. A caller that refers to something that
    /// does not exist gets a different answer from a refusal. The change is refused while a preview of the draft is
    /// planning (<see cref="DraftPreviewCheck"/>).
    /// </remarks>
    public static async ValueTask<Guid> AmendAsync(
        IEnvironmentRepository repository,
        IWorkflowReader workflows,
        ICurrentPrincipal principal,
        IOwnershipGuard ownership,
        Guid id,
        Guid versionId,
        Func<Domain.Aggregates.Delivery.Environments.Environment, Guid, EnvironmentVersion> change,
        CancellationToken ct)
    {
        var actorId = principal.RequirePrincipalId();
        var environment = await EnvironmentHandlers.LoadAsync(repository, ownership, id, ct);

        if (environment.FindVersion(versionId) is not { } draft)
            throw new NotFoundException("Environment Version", versionId);

        await DraftPreviewCheck.EnsureNotPlanningAsync(workflows, environment, draft, "changing it", ct);

        var version = change(environment, actorId);

        repository.Update(environment);
        return version.Id;
    }
}
