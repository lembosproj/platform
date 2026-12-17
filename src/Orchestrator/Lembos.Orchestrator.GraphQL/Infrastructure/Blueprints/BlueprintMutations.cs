using DispatchR;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

/// <remarks>
/// Every mutation's payload holds the blueprint, re-read by the input's id (see ADR009). The drafting commands return
/// the new version's id, so re-reading that would return null.
/// </remarks>
[MutationType]
public static partial class BlueprintMutations
{
    [Operation<CreateBlueprintCommand>]
    public static Task<BlueprintPayload> CreateBlueprintAsync(
        CreateBlueprintCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreateBlueprintCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<RenameBlueprintCommand>]
    public static Task<BlueprintPayload> RenameBlueprintAsync(
        RenameBlueprintCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameBlueprintCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<UpdateBlueprintDescriptionCommand>]
    public static Task<BlueprintPayload> UpdateBlueprintDescriptionAsync(
        UpdateBlueprintDescriptionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateBlueprintDescriptionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Changes the tool that applies this blueprint.</summary>
    [Operation<ChangeBlueprintToolTypeCommand>]
    public static Task<BlueprintPayload> ChangeBlueprintToolTypeAsync(
        ChangeBlueprintToolTypeCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeBlueprintToolTypeCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<ChangeBlueprintOwnerCommand>]
    public static Task<BlueprintPayload> ChangeBlueprintOwnerAsync(
        ChangeBlueprintOwnerCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeBlueprintOwnerCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Starts a version as a draft: a tag, and the content of the version it copies, or nothing.</summary>
    [Operation<StartBlueprintDraftCommand>]
    public static Task<BlueprintPayload> StartBlueprintDraftAsync(
        StartBlueprintDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<StartBlueprintDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Renames a draft. A published tag is what something pins to, and is never renamed.</summary>
    [Operation<RenameBlueprintDraftCommand>]
    public static Task<BlueprintPayload> RenameBlueprintDraftAsync(
        RenameBlueprintDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameBlueprintDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Changes a draft's notes on what changed in it.</summary>
    [Operation<SetBlueprintDraftNotesCommand>]
    public static Task<BlueprintPayload> SetBlueprintDraftNotesAsync(
        SetBlueprintDraftNotesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetBlueprintDraftNotesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Changes the tool a draft is applied with, and which build of it.</summary>
    [Operation<SetBlueprintDraftToolCommand>]
    public static Task<BlueprintPayload> SetBlueprintDraftToolAsync(
        SetBlueprintDraftToolCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetBlueprintDraftToolCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>
    /// Sets what a draft's drift check does not count: a chart's fields, or a module's attributes. The list replaces
    /// the draft's whole list.
    /// </summary>
    [Operation<SetBlueprintDraftDriftIgnoresCommand>]
    public static Task<BlueprintPayload> SetBlueprintDraftDriftIgnoresAsync(
        SetBlueprintDraftDriftIgnoresCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetBlueprintDraftDriftIgnoresCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>
    /// Proposes a source for one level of a draft and asks for it to be checked. The source changes only once the
    /// check finds the artifact.
    /// </summary>
    [Operation<SetBlueprintDraftSourceCommand>]
    public static Task<BlueprintPayload> SetBlueprintDraftSourceAsync(
        SetBlueprintDraftSourceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetBlueprintDraftSourceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>
    /// Saves a source without waiting for a check, for when the source host is down. Publishing still waits for a
    /// check.
    /// </summary>
    [Operation<SetBlueprintDraftSourceUncheckedCommand>]
    public static Task<BlueprintPayload> SetBlueprintDraftSourceUncheckedAsync(
        SetBlueprintDraftSourceUncheckedCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetBlueprintDraftSourceUncheckedCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>
    /// Records what a check of a draft's proposed source found. When the check found the artifact, the proposed source
    /// becomes the source.
    /// </summary>
    [Operation<RecordBlueprintDraftSourceCheckCommand>]
    public static Task<BlueprintPayload> RecordBlueprintDraftSourceCheckAsync(
        RecordBlueprintDraftSourceCheckCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RecordBlueprintDraftSourceCheckCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>
    /// Changes what a draft builds beyond its own module: whether each slot builds something, its tool, and the
    /// targets.
    /// </summary>
    [Operation<SetBlueprintDraftCompositionCommand>]
    public static Task<BlueprintPayload> SetBlueprintDraftCompositionAsync(
        SetBlueprintDraftCompositionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetBlueprintDraftCompositionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<AddInputDefinitionCommand>]
    public static Task<BlueprintPayload> AddInputDefinitionAsync(
        AddInputDefinitionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<AddInputDefinitionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<UpdateInputDefinitionCommand>]
    public static Task<BlueprintPayload> UpdateInputDefinitionAsync(
        UpdateInputDefinitionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateInputDefinitionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>
    /// Removes the named inputs from a draft. If one name matches no input, it removes none. The module then answers
    /// each removed input with its own default.
    /// </summary>
    [Operation<RemoveInputDefinitionsCommand>]
    public static Task<BlueprintPayload> RemoveInputDefinitionsAsync(
        RemoveInputDefinitionsCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveInputDefinitionsCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<AddOutputDefinitionCommand>]
    public static Task<BlueprintPayload> AddOutputDefinitionAsync(
        AddOutputDefinitionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<AddOutputDefinitionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<UpdateOutputDefinitionCommand>]
    public static Task<BlueprintPayload> UpdateOutputDefinitionAsync(
        UpdateOutputDefinitionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateOutputDefinitionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<RemoveOutputDefinitionCommand>]
    public static Task<BlueprintPayload> RemoveOutputDefinitionAsync(
        RemoveOutputDefinitionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveOutputDefinitionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>
    /// Names the environment blueprints a component or resource draft runs on, replacing the set. Empty leaves its
    /// environment outputs open.
    /// </summary>
    [Operation<SetBlueprintDraftRunsOnCommand>]
    public static Task<BlueprintPayload> SetBlueprintDraftRunsOnAsync(
        SetBlueprintDraftRunsOnCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetBlueprintDraftRunsOnCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Records what an environment blueprint draft answers for an output name it stopped publishing.</summary>
    [Operation<SetOutputFallbackCommand>]
    public static Task<BlueprintPayload> SetOutputFallbackAsync(
        SetOutputFallbackCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetOutputFallbackCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<RemoveOutputFallbackCommand>]
    public static Task<BlueprintPayload> RemoveOutputFallbackAsync(
        RemoveOutputFallbackCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveOutputFallbackCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Requires a slot dimension of every slot an environment built from the draft has.</summary>
    [Operation<SetBlueprintDraftDimensionCommand>]
    public static Task<BlueprintPayload> SetBlueprintDraftDimensionAsync(
        SetBlueprintDraftDimensionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetBlueprintDraftDimensionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Stops requiring a slot dimension of every slot.</summary>
    [Operation<RemoveBlueprintDraftDimensionCommand>]
    public static Task<BlueprintPayload> RemoveBlueprintDraftDimensionAsync(
        RemoveBlueprintDraftDimensionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RemoveBlueprintDraftDimensionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Removes a draft version and frees its tag.</summary>
    /// <remarks>
    /// Removal rather than withdrawal: a tag is unique within its owner whatever the version's status, so a
    /// withdrawn draft would keep its tag for ever. Nothing can pin a draft, so removing one breaks nothing.
    /// </remarks>
    [Operation<DiscardBlueprintDraftCommand>]
    public static Task<BlueprintPayload> DiscardBlueprintDraftAsync(
        DiscardBlueprintDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DiscardBlueprintDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Publishes a drafted version. It is refused until a check has found its artifact.</summary>
    [Operation<PublishBlueprintDraftCommand>]
    public static Task<BlueprintPayload> PublishBlueprintDraftAsync(
        PublishBlueprintDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<PublishBlueprintDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Marks a version as discouraged without withdrawing it.</summary>
    [Operation<DeprecateBlueprintVersionCommand>]
    public static Task<BlueprintPayload> DeprecateBlueprintVersionAsync(
        DeprecateBlueprintVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DeprecateBlueprintVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Takes a version out of service. Nothing may resolve from it.</summary>
    [Operation<WithdrawBlueprintVersionCommand>]
    public static Task<BlueprintPayload> WithdrawBlueprintVersionAsync(
        WithdrawBlueprintVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<WithdrawBlueprintVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<ReactivateBlueprintVersionCommand>]
    public static Task<BlueprintPayload> ReactivateBlueprintVersionAsync(
        ReactivateBlueprintVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ReactivateBlueprintVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<RequestBlueprintVersionCheckCommand>]
    public static Task<BlueprintPayload> RequestBlueprintVersionCheckAsync(
        RequestBlueprintVersionCheckCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RequestBlueprintVersionCheckCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<RecordBlueprintVersionAvailabilityCommand>]
    public static Task<BlueprintPayload> RecordBlueprintVersionAvailabilityAsync(
        RecordBlueprintVersionAvailabilityCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RecordBlueprintVersionAvailabilityCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Records one batch of what the worker read of a draft's module. The payload's id is the observation's.</summary>
    [Operation<RecordSourceInterfaceCommand>]
    public static Task<IdPayload> RecordSourceInterfaceAsync(
        RecordSourceInterfaceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordSourceInterfaceCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    /// <summary>
    /// Asks for a draft level's inputs, outputs or both to be brought to what its module declares, once a check has
    /// read it — follow <c>sourceInterface</c> for the outcome.
    /// </summary>
    [Operation<ImportBlueprintDraftInterfaceCommand>]
    public static Task<BlueprintPayload> ImportBlueprintDraftInterfaceAsync(
        ImportBlueprintDraftInterfaceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ImportBlueprintDraftInterfaceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<DeprecateBlueprintCommand>]
    public static Task<BlueprintPayload> DeprecateBlueprintAsync(
        DeprecateBlueprintCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DeprecateBlueprintCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Takes the blueprint out of service without deleting it.</summary>
    [Operation<ArchiveBlueprintCommand>]
    public static Task<BlueprintPayload> ArchiveBlueprintAsync(
        ArchiveBlueprintCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchiveBlueprintCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    [Operation<RestoreBlueprintCommand>]
    public static Task<BlueprintPayload> RestoreBlueprintAsync(
        RestoreBlueprintCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestoreBlueprintCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>
    /// Sets where the blueprint's documentation is read from, and reads it; an empty repository removes it. Follow its
    /// <c>documentation</c> for the read.
    /// </summary>
    [Operation<SetBlueprintDocumentationSourceCommand>]
    public static Task<BlueprintPayload> SetBlueprintDocumentationSourceAsync(
        SetBlueprintDocumentationSourceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetBlueprintDocumentationSourceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    /// <summary>Reads the blueprint's documentation again. Follow its <c>documentation</c> for the read.</summary>
    [Operation<RefreshBlueprintDocumentationCommand>]
    public static Task<BlueprintPayload> RefreshBlueprintDocumentationAsync(
        RefreshBlueprintDocumentationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RefreshBlueprintDocumentationCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, BlueprintPayload.Of, BlueprintPayload.Refused);

    private static async Task<BlueprintModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetBlueprintByIdQuery, BlueprintModel?>(
            new GetBlueprintByIdQuery(id), cancellationToken);
}

public sealed record BlueprintPayload(BlueprintModel? Blueprint, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static BlueprintPayload Of(BlueprintModel? blueprint) => new(blueprint, []);

    internal static BlueprintPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
