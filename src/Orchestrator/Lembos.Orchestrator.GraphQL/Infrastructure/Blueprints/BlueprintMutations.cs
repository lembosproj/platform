using DispatchR;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

/// <remarks>
/// Every mutation returns the blueprint, re-read by the input's id (see ADR009). The drafting commands return the
/// new version's id, so re-reading that would return null.
/// </remarks>
[MutationType]
public static partial class BlueprintMutations
{
    [Operation<CreateBlueprintCommand>]
    public static async Task<BlueprintModel?> CreateBlueprintAsync(
        CreateBlueprintCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreateBlueprintCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<RenameBlueprintCommand>]
    public static async Task<BlueprintModel?> RenameBlueprintAsync(
        RenameBlueprintCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameBlueprintCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdateBlueprintDescriptionCommand>]
    public static async Task<BlueprintModel?> UpdateBlueprintDescriptionAsync(
        UpdateBlueprintDescriptionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateBlueprintDescriptionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Changes the tool that applies this blueprint.</summary>
    [Operation<ChangeBlueprintToolTypeCommand>]
    public static async Task<BlueprintModel?> ChangeBlueprintToolTypeAsync(
        ChangeBlueprintToolTypeCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeBlueprintToolTypeCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeBlueprintOwnerCommand>]
    public static async Task<BlueprintModel?> ChangeBlueprintOwnerAsync(
        ChangeBlueprintOwnerCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeBlueprintOwnerCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Starts a version as a draft: a tag, and the content of the version it copies, or nothing.</summary>
    [Operation<DraftBlueprintVersionCommand>]
    public static async Task<BlueprintModel?> DraftBlueprintVersionAsync(
        DraftBlueprintVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DraftBlueprintVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Renames a draft. A published tag is what something pins to, and is never renamed.</summary>
    [Operation<RenameBlueprintDraftVersionCommand>]
    public static async Task<BlueprintModel?> RenameBlueprintDraftVersionAsync(
        RenameBlueprintDraftVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameBlueprintDraftVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Changes a draft's notes on what changed in it.</summary>
    [Operation<UpdateBlueprintDraftNotesCommand>]
    public static async Task<BlueprintModel?> UpdateBlueprintDraftNotesAsync(
        UpdateBlueprintDraftNotesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateBlueprintDraftNotesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Changes the tool a draft is applied with, and which build of it.</summary>
    [Operation<UpdateBlueprintDraftToolCommand>]
    public static async Task<BlueprintModel?> UpdateBlueprintDraftToolAsync(
        UpdateBlueprintDraftToolCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateBlueprintDraftToolCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Sets what a draft's drift check does not count: a chart's fields, or a module's attributes. The list replaces
    /// the draft's whole list.
    /// </summary>
    [Operation<SetBlueprintDraftDriftIgnoresCommand>]
    public static async Task<BlueprintModel?> SetBlueprintDraftDriftIgnoresAsync(
        SetBlueprintDraftDriftIgnoresCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetBlueprintDraftDriftIgnoresCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Proposes a source for one level of a draft and asks for it to be checked. The source changes only once the
    /// check finds the artifact.
    /// </summary>
    [Operation<ProposeBlueprintDraftSourceCommand>]
    public static async Task<BlueprintModel?> ProposeBlueprintDraftSourceAsync(
        ProposeBlueprintDraftSourceCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ProposeBlueprintDraftSourceCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Saves a source without waiting for a check, for when the source host is down. Publishing still waits for a
    /// check.
    /// </summary>
    [Operation<SaveBlueprintDraftSourceUncheckedCommand>]
    public static async Task<BlueprintModel?> SaveBlueprintDraftSourceUncheckedAsync(
        SaveBlueprintDraftSourceUncheckedCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SaveBlueprintDraftSourceUncheckedCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Records what a check of a draft's proposed source found. When the check found the artifact, the proposed source
    /// becomes the source.
    /// </summary>
    [Operation<RecordBlueprintDraftSourceCheckCommand>]
    public static async Task<BlueprintModel?> RecordBlueprintDraftSourceCheckAsync(
        RecordBlueprintDraftSourceCheckCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RecordBlueprintDraftSourceCheckCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Changes what a draft builds beyond its own module: whether each slot builds something, its tool, and the
    /// targets.
    /// </summary>
    [Operation<UpdateBlueprintDraftCompositionCommand>]
    public static async Task<BlueprintModel?> UpdateBlueprintDraftCompositionAsync(
        UpdateBlueprintDraftCompositionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateBlueprintDraftCompositionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<AddInputDefinitionCommand>]
    public static async Task<BlueprintModel?> AddInputDefinitionAsync(
        AddInputDefinitionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<AddInputDefinitionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdateInputDefinitionCommand>]
    public static async Task<BlueprintModel?> UpdateInputDefinitionAsync(
        UpdateInputDefinitionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateInputDefinitionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Removes the named inputs from a draft. If one name matches no input, it removes none. The module then answers
    /// each removed input with its own default.
    /// </summary>
    [Operation<RemoveInputDefinitionsCommand>]
    public static async Task<BlueprintModel?> RemoveInputDefinitionsAsync(
        RemoveInputDefinitionsCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveInputDefinitionsCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<AddOutputDefinitionCommand>]
    public static async Task<BlueprintModel?> AddOutputDefinitionAsync(
        AddOutputDefinitionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<AddOutputDefinitionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<UpdateOutputDefinitionCommand>]
    public static async Task<BlueprintModel?> UpdateOutputDefinitionAsync(
        UpdateOutputDefinitionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateOutputDefinitionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RemoveOutputDefinitionCommand>]
    public static async Task<BlueprintModel?> RemoveOutputDefinitionAsync(
        RemoveOutputDefinitionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveOutputDefinitionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>
    /// Names the environment blueprints a component or resource draft runs on, replacing the set. Empty leaves its
    /// environment outputs open.
    /// </summary>
    [Operation<SetBlueprintDraftRunsOnCommand>]
    public static async Task<BlueprintModel?> SetBlueprintDraftRunsOnAsync(
        SetBlueprintDraftRunsOnCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetBlueprintDraftRunsOnCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Records what an environment blueprint draft answers for an output name it stopped publishing.</summary>
    [Operation<SetOutputFallbackCommand>]
    public static async Task<BlueprintModel?> SetOutputFallbackAsync(
        SetOutputFallbackCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetOutputFallbackCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RemoveOutputFallbackCommand>]
    public static async Task<BlueprintModel?> RemoveOutputFallbackAsync(
        RemoveOutputFallbackCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveOutputFallbackCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Requires a slot dimension of every slot an environment built from the draft has.</summary>
    [Operation<SetBlueprintDraftDimensionCommand>]
    public static async Task<BlueprintModel?> SetBlueprintDraftDimensionAsync(
        SetBlueprintDraftDimensionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetBlueprintDraftDimensionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Stops requiring a slot dimension of every slot.</summary>
    [Operation<RemoveBlueprintDraftDimensionCommand>]
    public static async Task<BlueprintModel?> RemoveBlueprintDraftDimensionAsync(
        RemoveBlueprintDraftDimensionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RemoveBlueprintDraftDimensionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Removes a draft version and frees its tag.</summary>
    /// <remarks>
    /// Removal rather than withdrawal: a tag is unique within its owner whatever the version's status, so a
    /// withdrawn draft would keep its tag for ever. Nothing can pin a draft, so removing one breaks nothing.
    /// </remarks>
    [Operation<DiscardBlueprintDraftVersionCommand>]
    public static async Task<BlueprintModel?> DiscardBlueprintDraftVersionAsync(
        DiscardBlueprintDraftVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DiscardBlueprintDraftVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Publishes a drafted version. It is refused until a check has found its artifact.</summary>
    [Operation<PublishExistingBlueprintVersionCommand>]
    public static async Task<BlueprintModel?> PublishExistingBlueprintVersionAsync(
        PublishExistingBlueprintVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<PublishExistingBlueprintVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Marks a version as discouraged without withdrawing it.</summary>
    [Operation<DeprecateBlueprintVersionCommand>]
    public static async Task<BlueprintModel?> DeprecateBlueprintVersionAsync(
        DeprecateBlueprintVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DeprecateBlueprintVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Takes a version out of service. Nothing may resolve from it.</summary>
    [Operation<WithdrawBlueprintVersionCommand>]
    public static async Task<BlueprintModel?> WithdrawBlueprintVersionAsync(
        WithdrawBlueprintVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<WithdrawBlueprintVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ReactivateBlueprintVersionCommand>]
    public static async Task<BlueprintModel?> ReactivateBlueprintVersionAsync(
        ReactivateBlueprintVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ReactivateBlueprintVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RequestBlueprintVersionCheckCommand>]
    public static async Task<BlueprintModel?> RequestBlueprintVersionCheckAsync(
        RequestBlueprintVersionCheckCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RequestBlueprintVersionCheckCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RecordBlueprintVersionAvailabilityCommand>]
    public static async Task<BlueprintModel?> RecordBlueprintVersionAvailabilityAsync(
        RecordBlueprintVersionAvailabilityCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RecordBlueprintVersionAvailabilityCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Records one batch of what the worker read of a draft's module. Returns the observation's id.</summary>
    [Operation<RecordSourceInterfaceCommand>]
    public static async Task<Guid> RecordSourceInterfaceAsync(
        RecordSourceInterfaceCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordSourceInterfaceCommand, Guid>(input, cancellationToken);

    /// <summary>
    /// Asks for a draft level's inputs, outputs or both to be brought to what its module declares, once a check has
    /// read it — follow <c>sourceInterface</c> for the outcome.
    /// </summary>
    [Operation<ImportFromSourceCommand>]
    public static async Task<BlueprintModel?> ImportFromSourceAsync(
        ImportFromSourceCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ImportFromSourceCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<DeprecateBlueprintCommand>]
    public static async Task<BlueprintModel?> DeprecateBlueprintAsync(
        DeprecateBlueprintCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DeprecateBlueprintCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Takes the blueprint out of service without deleting it.</summary>
    [Operation<ArchiveBlueprintCommand>]
    public static async Task<BlueprintModel?> ArchiveBlueprintAsync(
        ArchiveBlueprintCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchiveBlueprintCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestoreBlueprintCommand>]
    public static async Task<BlueprintModel?> RestoreBlueprintAsync(
        RestoreBlueprintCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestoreBlueprintCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }
    private static async Task<BlueprintModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetBlueprintByIdQuery, BlueprintModel?>(
            new GetBlueprintByIdQuery(id), cancellationToken);
}
