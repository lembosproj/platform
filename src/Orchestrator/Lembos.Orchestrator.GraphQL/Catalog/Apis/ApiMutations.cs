using DispatchR;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Apis;

/// <remarks>
/// Every mutation returns the Api, re-read by the input's id rather than the command's return value (see ADR009).
/// <c>DraftApiSpecVersion</c> and <c>PublishApiSpecVersion</c> return the version's id, so re-reading that would
/// return null. Only <c>createApi</c> uses the returned id.
/// </remarks>
[MutationType]
public static partial class ApiMutations
{
    [Operation<CreateApiCommand>]
    public static async Task<ApiModel?> CreateApiAsync(
        CreateApiCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreateApiCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<RenameApiCommand>]
    public static async Task<ApiModel?> RenameApiAsync(
        RenameApiCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameApiCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Replaces the description, tags and links in one write.</summary>
    [Operation<UpdateApiMetadataCommand>]
    public static async Task<ApiModel?> UpdateApiMetadataAsync(
        UpdateApiMetadataCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateApiMetadataCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeApiOwnerCommand>]
    public static async Task<ApiModel?> ChangeApiOwnerAsync(
        ChangeApiOwnerCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeApiOwnerCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Changes the interface style — <c>OpenApi</c>, <c>GraphQL</c>, <c>Grpc</c>, <c>AsyncApi</c>.</summary>
    [Operation<ChangeApiTypeCommand>]
    public static async Task<ApiModel?> ChangeApiTypeAsync(
        ChangeApiTypeCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeApiTypeCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeApiLifecycleCommand>]
    public static async Task<ApiModel?> ChangeApiLifecycleAsync(
        ChangeApiLifecycleCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeApiLifecycleCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Attaches the Api to a software system, or detaches it when null.</summary>
    [Operation<ChangeApiSoftwareSystemCommand>]
    public static async Task<ApiModel?> ChangeApiSoftwareSystemAsync(
        ChangeApiSoftwareSystemCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeApiSoftwareSystemCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Starts a spec version as a draft — empty, or from another version's document.</summary>
    [Operation<DraftApiSpecVersionCommand>]
    public static async Task<ApiModel?> DraftApiSpecVersionAsync(
        DraftApiSpecVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        // Returns the new version's id, not the Api's — see the note on this class.
        await mediator.SendAsync<DraftApiSpecVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Adds a spec version and publishes it in one step.</summary>
    [Operation<PublishApiSpecVersionCommand>]
    public static async Task<ApiModel?> PublishApiSpecVersionAsync(
        PublishApiSpecVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<PublishApiSpecVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Sets the document of a draft spec version: inline, or by where it lives.</summary>
    [Operation<SetApiSpecDraftDocumentCommand>]
    public static async Task<ApiModel?> SetApiSpecDraftDocumentAsync(
        SetApiSpecDraftDocumentCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetApiSpecDraftDocumentCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<SetApiSpecDraftNotesCommand>]
    public static async Task<ApiModel?> SetApiSpecDraftNotesAsync(
        SetApiSpecDraftNotesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<SetApiSpecDraftNotesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RenameApiSpecDraftCommand>]
    public static async Task<ApiModel?> RenameApiSpecDraftAsync(
        RenameApiSpecDraftCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameApiSpecDraftCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Removes a draft spec version outright, freeing its tag.</summary>
    [Operation<DiscardApiSpecDraftCommand>]
    public static async Task<ApiModel?> DiscardApiSpecDraftAsync(
        DiscardApiSpecDraftCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<DiscardApiSpecDraftCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<PublishApiSpecDraftVersionCommand>]
    public static async Task<ApiModel?> PublishApiSpecDraftVersionAsync(
        PublishApiSpecDraftVersionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<PublishApiSpecDraftVersionCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Takes the Api out of service without deleting it.</summary>
    [Operation<ArchiveApiCommand>]
    public static async Task<ApiModel?> ArchiveApiAsync(
        ArchiveApiCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchiveApiCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestoreApiCommand>]
    public static async Task<ApiModel?> RestoreApiAsync(
        RestoreApiCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestoreApiCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    private static async Task<ApiModel?> Reread(Guid id, IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetApiByIdQuery, ApiModel?>(new GetApiByIdQuery(id), cancellationToken);
}
