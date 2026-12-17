using DispatchR;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Apis;

/// <remarks>
/// Every mutation's payload holds the Api, re-read by the input's id rather than the command's return value (see
/// ADR009). <c>StartApiSpecDraft</c> and <c>PublishApiSpecVersion</c> return the version's id, so re-reading that
/// would return null. Only <c>createApi</c> uses the returned id.
/// </remarks>
[MutationType]
public static partial class ApiMutations
{
    [Operation<CreateApiCommand>]
    public static Task<ApiPayload> CreateApiAsync(
        CreateApiCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreateApiCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    [Operation<RenameApiCommand>]
    public static Task<ApiPayload> RenameApiAsync(
        RenameApiCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameApiCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    /// <summary>Replaces the description, tags and links in one write.</summary>
    [Operation<UpdateApiMetadataCommand>]
    public static Task<ApiPayload> UpdateApiMetadataAsync(
        UpdateApiMetadataCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateApiMetadataCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    [Operation<ChangeApiOwnerCommand>]
    public static Task<ApiPayload> ChangeApiOwnerAsync(
        ChangeApiOwnerCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeApiOwnerCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    /// <summary>Changes the interface style — <c>OpenApi</c>, <c>GraphQL</c>, <c>Grpc</c>, <c>AsyncApi</c>.</summary>
    [Operation<ChangeApiTypeCommand>]
    public static Task<ApiPayload> ChangeApiTypeAsync(
        ChangeApiTypeCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeApiTypeCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    [Operation<ChangeApiLifecycleCommand>]
    public static Task<ApiPayload> ChangeApiLifecycleAsync(
        ChangeApiLifecycleCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeApiLifecycleCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    /// <summary>Attaches the Api to a software system, or detaches it when null.</summary>
    [Operation<ChangeApiSoftwareSystemCommand>]
    public static Task<ApiPayload> ChangeApiSoftwareSystemAsync(
        ChangeApiSoftwareSystemCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeApiSoftwareSystemCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    /// <summary>Starts a spec version as a draft — empty, or from another version's document.</summary>
    [Operation<StartApiSpecDraftCommand>]
    public static Task<ApiPayload> StartApiSpecDraftAsync(
        StartApiSpecDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            // Returns the new version's id, not the Api's — see the note on this class.
            await mediator.SendAsync<StartApiSpecDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    /// <summary>Adds a spec version and publishes it in one step.</summary>
    [Operation<PublishApiSpecVersionCommand>]
    public static Task<ApiPayload> PublishApiSpecVersionAsync(
        PublishApiSpecVersionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<PublishApiSpecVersionCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    /// <summary>Sets the document of a draft spec version: inline, or by where it lives.</summary>
    [Operation<SetApiSpecDraftDocumentCommand>]
    public static Task<ApiPayload> SetApiSpecDraftDocumentAsync(
        SetApiSpecDraftDocumentCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetApiSpecDraftDocumentCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    [Operation<SetApiSpecDraftNotesCommand>]
    public static Task<ApiPayload> SetApiSpecDraftNotesAsync(
        SetApiSpecDraftNotesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetApiSpecDraftNotesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    [Operation<RenameApiSpecDraftCommand>]
    public static Task<ApiPayload> RenameApiSpecDraftAsync(
        RenameApiSpecDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameApiSpecDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    /// <summary>Removes a draft spec version outright, freeing its tag.</summary>
    [Operation<DiscardApiSpecDraftCommand>]
    public static Task<ApiPayload> DiscardApiSpecDraftAsync(
        DiscardApiSpecDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<DiscardApiSpecDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    [Operation<PublishApiSpecDraftCommand>]
    public static Task<ApiPayload> PublishApiSpecDraftAsync(
        PublishApiSpecDraftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<PublishApiSpecDraftCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    /// <summary>Takes the Api out of service without deleting it.</summary>
    [Operation<ArchiveApiCommand>]
    public static Task<ApiPayload> ArchiveApiAsync(
        ArchiveApiCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchiveApiCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    [Operation<RestoreApiCommand>]
    public static Task<ApiPayload> RestoreApiAsync(
        RestoreApiCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestoreApiCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    /// <summary>
    /// Sets where the API's documentation is read from, and reads it; an empty repository removes it. Follow its
    /// <c>documentation</c> for the read.
    /// </summary>
    [Operation<SetApiDocumentationSourceCommand>]
    public static Task<ApiPayload> SetApiDocumentationSourceAsync(
        SetApiDocumentationSourceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetApiDocumentationSourceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    /// <summary>Reads the API's documentation again. Follow its <c>documentation</c> for the read.</summary>
    [Operation<RefreshApiDocumentationCommand>]
    public static Task<ApiPayload> RefreshApiDocumentationAsync(
        RefreshApiDocumentationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RefreshApiDocumentationCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ApiPayload.Of, ApiPayload.Refused);

    private static async Task<ApiModel?> Reread(Guid id, IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetApiByIdQuery, ApiModel?>(new GetApiByIdQuery(id), cancellationToken);
}

public sealed record ApiPayload(ApiModel? Api, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static ApiPayload Of(ApiModel? api) => new(api, []);

    internal static ApiPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
