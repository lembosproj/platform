using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.Environments;

/// <remarks>
/// A mutation that returns the environment re-reads it by the input's id (see ADR009). The version commands return
/// the version's id, so re-reading that would return null.
/// </remarks>
[MutationType]
public static partial class EnvironmentMutations
{
    /// <summary>Creates a new environment. What it is made of is declared by publishing a version.</summary>
    [Operation<CreateEnvironmentCommand>]
    public static async Task<EnvironmentModel?> CreateEnvironmentAsync(
        CreateEnvironmentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreateEnvironmentCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    /// <summary>Publishes a version, so new realisations resolve from it. Returns the new version's id.</summary>
    [Operation<PublishEnvironmentVersionCommand>]
    public static async Task<Guid> PublishEnvironmentVersionAsync(
        PublishEnvironmentVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<PublishEnvironmentVersionCommand, Guid>(input, cancellationToken);

    /// <summary>Removes a draft version and frees its tag.</summary>
    /// <remarks>
    /// Removal rather than withdrawal: a tag is unique within its environment whatever the version's status, so a
    /// withdrawn draft would keep its tag for ever. Nothing can pin a draft, so removing one breaks nothing.
    /// </remarks>
    [Operation<DiscardEnvironmentDraftVersionCommand>]
    public static async Task<EnvironmentModel?> DiscardEnvironmentDraftVersionAsync(
        DiscardEnvironmentDraftVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DiscardEnvironmentDraftVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    // ── A draft, section by section (ADR017) ──

    /// <summary>
    /// Starts a draft on a target, empty or from another version. Returns the draft's id, which the caller cannot
    /// derive.
    /// </summary>
    [Operation<StartEnvironmentDraftCommand>]
    public static async Task<Guid> StartEnvironmentDraftAsync(
        StartEnvironmentDraftCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<StartEnvironmentDraftCommand, Guid>(input, cancellationToken);

    /// <summary>
    /// Corrects a draft's tag. Only a draft's tag can change, because a realisation records a published tag.
    /// </summary>
    [Operation<RenameEnvironmentDraftCommand>]
    public static async Task<EnvironmentModel?> RenameEnvironmentDraftAsync(
        RenameEnvironmentDraftCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameEnvironmentDraftCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Replaces a draft's notes: what this version changes and why, as its readers see it.</summary>
    [Operation<SetEnvironmentDraftNotesCommand>]
    public static async Task<EnvironmentModel?> SetEnvironmentDraftNotesAsync(
        SetEnvironmentDraftNotesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetEnvironmentDraftNotesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<SetEnvironmentDraftBlueprintVersionCommand>]
    public static async Task<EnvironmentModel?> SetEnvironmentDraftBlueprintVersionAsync(
        SetEnvironmentDraftBlueprintVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetEnvironmentDraftBlueprintVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Sets where a draft runs: its execution target, required capabilities, and whether slots may name their own.
    /// </summary>
    [Operation<SetEnvironmentDraftHostingCommand>]
    public static async Task<EnvironmentModel?> SetEnvironmentDraftHostingAsync(
        SetEnvironmentDraftHostingCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetEnvironmentDraftHostingCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Names an execution target on a draft, or replaces the one under the key it is given (ADR011).</summary>
    [Operation<SetEnvironmentDraftTargetCommand>]
    public static async Task<EnvironmentModel?> SetEnvironmentDraftTargetAsync(
        SetEnvironmentDraftTargetCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetEnvironmentDraftTargetCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Removes a target from a draft. It never removes the home target: another target must take over first.
    /// </summary>
    [Operation<RemoveEnvironmentDraftTargetCommand>]
    public static async Task<EnvironmentModel?> RemoveEnvironmentDraftTargetAsync(
        RemoveEnvironmentDraftTargetCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveEnvironmentDraftTargetCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Adds a slot to a draft, or replaces one whole.</summary>
    [Operation<SetEnvironmentDraftSlotCommand>]
    public static async Task<EnvironmentModel?> SetEnvironmentDraftSlotAsync(
        SetEnvironmentDraftSlotCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetEnvironmentDraftSlotCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Removes a slot from a draft. A slot that the version in force still realises must be drained first. Publishing
    /// reports that, not this mutation.
    /// </summary>
    [Operation<RemoveEnvironmentDraftSlotCommand>]
    public static async Task<EnvironmentModel?> RemoveEnvironmentDraftSlotAsync(
        RemoveEnvironmentDraftSlotCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveEnvironmentDraftSlotCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Declares an output on a draft, or replaces the one of the same name.</summary>
    [Operation<SetEnvironmentDraftOutputCommand>]
    public static async Task<EnvironmentModel?> SetEnvironmentDraftOutputAsync(
        SetEnvironmentDraftOutputCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetEnvironmentDraftOutputCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RemoveEnvironmentDraftOutputCommand>]
    public static async Task<EnvironmentModel?> RemoveEnvironmentDraftOutputAsync(
        RemoveEnvironmentDraftOutputCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveEnvironmentDraftOutputCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Answers one of the foundation's inputs on a draft.</summary>
    [Operation<SetEnvironmentDraftInputValueCommand>]
    public static async Task<EnvironmentModel?> SetEnvironmentDraftInputValueAsync(
        SetEnvironmentDraftInputValueCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetEnvironmentDraftInputValueCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Sets the whole order in which a release reaches a draft's slots: the slots that each slot depends on.
    /// </summary>
    [Operation<SetEnvironmentDraftSlotOrderCommand>]
    public static async Task<EnvironmentModel?> SetEnvironmentDraftSlotOrderAsync(
        SetEnvironmentDraftSlotOrderCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetEnvironmentDraftSlotOrderCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Answers one input whole, with every part of it. It replaces everything the draft set for that input before.
    /// </summary>
    [Operation<SetEnvironmentDraftInputCommand>]
    public static async Task<EnvironmentModel?> SetEnvironmentDraftInputAsync(
        SetEnvironmentDraftInputCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetEnvironmentDraftInputCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ClearEnvironmentDraftInputValueCommand>]
    public static async Task<EnvironmentModel?> ClearEnvironmentDraftInputValueAsync(
        ClearEnvironmentDraftInputValueCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ClearEnvironmentDraftInputValueCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<PublishExistingEnvironmentVersionCommand>]
    public static async Task<EnvironmentModel?> PublishExistingEnvironmentVersionAsync(
        PublishExistingEnvironmentVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<PublishExistingEnvironmentVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Discourages a version without making it unresolvable for anything already pinned to it.</summary>
    [Operation<DeprecateEnvironmentVersionCommand>]
    public static async Task<EnvironmentModel?> DeprecateEnvironmentVersionAsync(
        DeprecateEnvironmentVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DeprecateEnvironmentVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Takes a version out of service. Nothing may resolve through it afterwards.</summary>
    [Operation<WithdrawEnvironmentVersionCommand>]
    public static async Task<EnvironmentModel?> WithdrawEnvironmentVersionAsync(
        WithdrawEnvironmentVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<WithdrawEnvironmentVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RenameEnvironmentCommand>]
    public static async Task<EnvironmentModel?> RenameEnvironmentAsync(
        RenameEnvironmentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameEnvironmentCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdateEnvironmentDescriptionCommand>]
    public static async Task<EnvironmentModel?> UpdateEnvironmentDescriptionAsync(
        UpdateEnvironmentDescriptionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateEnvironmentDescriptionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Moves the environment to another platform group.</summary>
    [Operation<ChangeEnvironmentOwnerCommand>]
    public static async Task<EnvironmentModel?> ChangeEnvironmentOwnerAsync(
        ChangeEnvironmentOwnerCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeEnvironmentOwnerCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Retires the environment: no new versions and no new realisations. Running instances stay. They are drained one
    /// slot at a time.
    /// </summary>
    [Operation<ArchiveEnvironmentCommand>]
    public static async Task<EnvironmentModel?> ArchiveEnvironmentAsync(
        ArchiveEnvironmentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchiveEnvironmentCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Tears the whole environment down. A teardown workflow drains every slot, tears each slot's level down once it is
    /// empty, and then tears down the foundation the slots share. Returns the teardown workflow.
    /// </summary>
    [Operation<TearDownEnvironmentCommand>]
    public static async Task<WorkflowDto?> TearDownEnvironmentAsync(
        TearDownEnvironmentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<TearDownEnvironmentCommand, Guid>(input, cancellationToken);
        return await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id), cancellationToken);
    }

    /// <summary>
    /// Stops every release from entering the environment until the freeze is lifted. A deployment already going
    /// finishes. Unlike cordoning a slot, it also holds updates to what already runs.
    /// </summary>
    [Operation<FreezeEnvironmentReleasesCommand>]
    public static async Task<EnvironmentModel?> FreezeEnvironmentReleasesAsync(
        FreezeEnvironmentReleasesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<FreezeEnvironmentReleasesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Lets releases enter the environment again. Releases that waited for the freeze continue.</summary>
    [Operation<UnfreezeEnvironmentReleasesCommand>]
    public static async Task<EnvironmentModel?> UnfreezeEnvironmentReleasesAsync(
        UnfreezeEnvironmentReleasesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UnfreezeEnvironmentReleasesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestoreEnvironmentCommand>]
    public static async Task<EnvironmentModel?> RestoreEnvironmentAsync(
        RestoreEnvironmentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestoreEnvironmentCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    private static async Task<EnvironmentModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetEnvironmentByIdQuery, EnvironmentModel?>(
            new GetEnvironmentByIdQuery(id), cancellationToken);
}
