using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.GraphQL.Automation.Workflows;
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
    public static Task<EnvironmentPayload> CreateEnvironmentAsync(
        CreateEnvironmentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreateEnvironmentCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>Publishes a version, so new realisations resolve from it. Returns the new version's id.</summary>
    [Operation<PublishEnvironmentVersionCommand>]
    public static Task<IdPayload> PublishEnvironmentVersionAsync(
        PublishEnvironmentVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<PublishEnvironmentVersionCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    /// <summary>Removes a draft version and frees its tag.</summary>
    /// <remarks>
    /// Removal rather than withdrawal: a tag is unique within its environment whatever the version's status, so a
    /// withdrawn draft would keep its tag for ever. Nothing can pin a draft, so removing one breaks nothing.
    /// </remarks>
    [Operation<DiscardEnvironmentDraftVersionCommand>]
    public static Task<EnvironmentPayload> DiscardEnvironmentDraftVersionAsync(
        DiscardEnvironmentDraftVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DiscardEnvironmentDraftVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    // ── A draft, section by section (ADR017) ──

    /// <summary>
    /// Starts a draft on a target, empty or from another version. Returns the draft's id, which the caller cannot
    /// derive.
    /// </summary>
    [Operation<StartEnvironmentDraftCommand>]
    public static Task<IdPayload> StartEnvironmentDraftAsync(
        StartEnvironmentDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<StartEnvironmentDraftCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    /// <summary>
    /// Corrects a draft's tag. Only a draft's tag can change, because a realisation records a published tag.
    /// </summary>
    [Operation<RenameEnvironmentDraftCommand>]
    public static Task<EnvironmentPayload> RenameEnvironmentDraftAsync(
        RenameEnvironmentDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameEnvironmentDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>Replaces a draft's notes: what this version changes and why, as its readers see it.</summary>
    [Operation<SetEnvironmentDraftNotesCommand>]
    public static Task<EnvironmentPayload> SetEnvironmentDraftNotesAsync(
        SetEnvironmentDraftNotesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetEnvironmentDraftNotesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    [Operation<SetEnvironmentDraftBlueprintVersionCommand>]
    public static Task<EnvironmentPayload> SetEnvironmentDraftBlueprintVersionAsync(
        SetEnvironmentDraftBlueprintVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetEnvironmentDraftBlueprintVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>
    /// Sets where a draft runs: its execution target, required capabilities, and whether slots may name their own.
    /// </summary>
    [Operation<SetEnvironmentDraftHostingCommand>]
    public static Task<EnvironmentPayload> SetEnvironmentDraftHostingAsync(
        SetEnvironmentDraftHostingCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetEnvironmentDraftHostingCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>Names an execution target on a draft, or replaces the one under the key it is given (ADR011).</summary>
    [Operation<SetEnvironmentDraftTargetCommand>]
    public static Task<EnvironmentPayload> SetEnvironmentDraftTargetAsync(
        SetEnvironmentDraftTargetCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetEnvironmentDraftTargetCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>
    /// Removes a target from a draft. It never removes the home target: another target must take over first.
    /// </summary>
    [Operation<RemoveEnvironmentDraftTargetCommand>]
    public static Task<EnvironmentPayload> RemoveEnvironmentDraftTargetAsync(
        RemoveEnvironmentDraftTargetCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveEnvironmentDraftTargetCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>Adds a slot to a draft, or replaces one whole.</summary>
    [Operation<SetEnvironmentDraftSlotCommand>]
    public static Task<EnvironmentPayload> SetEnvironmentDraftSlotAsync(
        SetEnvironmentDraftSlotCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetEnvironmentDraftSlotCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>
    /// Removes a slot from a draft. A slot that the version in force still realises must be drained first. Publishing
    /// reports that, not this mutation.
    /// </summary>
    [Operation<RemoveEnvironmentDraftSlotCommand>]
    public static Task<EnvironmentPayload> RemoveEnvironmentDraftSlotAsync(
        RemoveEnvironmentDraftSlotCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveEnvironmentDraftSlotCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>Declares an output on a draft, or replaces the one of the same name.</summary>
    [Operation<SetEnvironmentDraftOutputCommand>]
    public static Task<EnvironmentPayload> SetEnvironmentDraftOutputAsync(
        SetEnvironmentDraftOutputCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetEnvironmentDraftOutputCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    [Operation<RemoveEnvironmentDraftOutputCommand>]
    public static Task<EnvironmentPayload> RemoveEnvironmentDraftOutputAsync(
        RemoveEnvironmentDraftOutputCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveEnvironmentDraftOutputCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>
    /// Sets the whole order in which a release reaches a draft's slots: the slots that each slot depends on.
    /// </summary>
    [Operation<SetEnvironmentDraftSlotOrderCommand>]
    public static Task<EnvironmentPayload> SetEnvironmentDraftSlotOrderAsync(
        SetEnvironmentDraftSlotOrderCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetEnvironmentDraftSlotOrderCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>
    /// Answers one input whole, with every part of it. It replaces everything the draft set for that input before.
    /// </summary>
    [Operation<SetEnvironmentDraftInputCommand>]
    public static Task<EnvironmentPayload> SetEnvironmentDraftInputAsync(
        SetEnvironmentDraftInputCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetEnvironmentDraftInputCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    [Operation<PublishExistingEnvironmentVersionCommand>]
    public static Task<EnvironmentPayload> PublishExistingEnvironmentVersionAsync(
        PublishExistingEnvironmentVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<PublishExistingEnvironmentVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>Discourages a version without making it unresolvable for anything already pinned to it.</summary>
    [Operation<DeprecateEnvironmentVersionCommand>]
    public static Task<EnvironmentPayload> DeprecateEnvironmentVersionAsync(
        DeprecateEnvironmentVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DeprecateEnvironmentVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>Takes a version out of service. Nothing may resolve through it afterwards.</summary>
    [Operation<WithdrawEnvironmentVersionCommand>]
    public static Task<EnvironmentPayload> WithdrawEnvironmentVersionAsync(
        WithdrawEnvironmentVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<WithdrawEnvironmentVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    [Operation<RenameEnvironmentCommand>]
    public static Task<EnvironmentPayload> RenameEnvironmentAsync(
        RenameEnvironmentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameEnvironmentCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    [Operation<UpdateEnvironmentDescriptionCommand>]
    public static Task<EnvironmentPayload> UpdateEnvironmentDescriptionAsync(
        UpdateEnvironmentDescriptionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateEnvironmentDescriptionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>Moves the environment to another platform group.</summary>
    [Operation<ChangeEnvironmentOwnerCommand>]
    public static Task<EnvironmentPayload> ChangeEnvironmentOwnerAsync(
        ChangeEnvironmentOwnerCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeEnvironmentOwnerCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>
    /// Retires the environment: no new versions and no new realisations. Running instances stay. They are drained one
    /// slot at a time.
    /// </summary>
    [Operation<ArchiveEnvironmentCommand>]
    public static Task<EnvironmentPayload> ArchiveEnvironmentAsync(
        ArchiveEnvironmentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchiveEnvironmentCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>
    /// Tears the whole environment down. A teardown workflow drains every slot, tears each slot's level down once it is
    /// empty, and then tears down the foundation the slots share. Returns the teardown workflow.
    /// </summary>
    [Operation<TearDownEnvironmentCommand>]
    public static Task<WorkflowPayload> TearDownEnvironmentAsync(
        TearDownEnvironmentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<TearDownEnvironmentCommand, Guid>(input, cancellationToken);
            return await mediator.SendAsync<GetWorkflowQuery, WorkflowDto?>(new GetWorkflowQuery(id), cancellationToken);
        }, WorkflowPayload.Of, WorkflowPayload.Refused);

    /// <summary>
    /// Stops every release from entering the environment until the freeze is lifted. A deployment already going
    /// finishes. Unlike cordoning a slot, it also holds updates to what already runs.
    /// </summary>
    [Operation<FreezeEnvironmentReleasesCommand>]
    public static Task<EnvironmentPayload> FreezeEnvironmentReleasesAsync(
        FreezeEnvironmentReleasesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<FreezeEnvironmentReleasesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    /// <summary>Lets releases enter the environment again. Releases that waited for the freeze continue.</summary>
    [Operation<UnfreezeEnvironmentReleasesCommand>]
    public static Task<EnvironmentPayload> UnfreezeEnvironmentReleasesAsync(
        UnfreezeEnvironmentReleasesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UnfreezeEnvironmentReleasesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    [Operation<RestoreEnvironmentCommand>]
    public static Task<EnvironmentPayload> RestoreEnvironmentAsync(
        RestoreEnvironmentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestoreEnvironmentCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, EnvironmentPayload.Of, EnvironmentPayload.Refused);

    private static async Task<EnvironmentModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetEnvironmentByIdQuery, EnvironmentModel?>(
            new GetEnvironmentByIdQuery(id), cancellationToken);
}

public sealed record EnvironmentPayload(EnvironmentModel? Environment, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static EnvironmentPayload Of(EnvironmentModel? environment) => new(environment, []);

    internal static EnvironmentPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
