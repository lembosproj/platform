using DispatchR;
using Lembos.Orchestrator.Application.Catalog.Docs;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Resources;

/// <remarks>Every mutation's payload holds the resource, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class ResourceMutations
{
    [Operation<CreateResourceCommand>]
    public static Task<ResourcePayload> CreateResourceAsync(
        CreateResourceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            var id = await mediator.SendAsync<CreateResourceCommand, Guid>(input, cancellationToken);
            return await Reread(id, mediator, cancellationToken);
        }, ResourcePayload.Of, ResourcePayload.Refused);

    [Operation<RenameResourceCommand>]
    public static Task<ResourcePayload> RenameResourceAsync(
        RenameResourceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RenameResourceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ResourcePayload.Of, ResourcePayload.Refused);

    /// <summary>Replaces the description, tags and links in one write.</summary>
    [Operation<UpdateResourceMetadataCommand>]
    public static Task<ResourcePayload> UpdateResourceMetadataAsync(
        UpdateResourceMetadataCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<UpdateResourceMetadataCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ResourcePayload.Of, ResourcePayload.Refused);

    [Operation<ChangeResourceOwnerCommand>]
    public static Task<ResourcePayload> ChangeResourceOwnerAsync(
        ChangeResourceOwnerCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeResourceOwnerCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ResourcePayload.Of, ResourcePayload.Refused);

    [Operation<ChangeResourceBlueprintCommand>]
    public static Task<ResourcePayload> ChangeResourceBlueprintAsync(
        ChangeResourceBlueprintCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeResourceBlueprintCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ResourcePayload.Of, ResourcePayload.Refused);

    [Operation<ChangeResourceSoftwareSystemCommand>]
    public static Task<ResourcePayload> ChangeResourceSoftwareSystemAsync(
        ChangeResourceSoftwareSystemCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ChangeResourceSoftwareSystemCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ResourcePayload.Of, ResourcePayload.Refused);

    [Operation<SetResourceDependenciesCommand>]
    public static Task<ResourcePayload> SetResourceDependenciesAsync(
        SetResourceDependenciesCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetResourceDependenciesCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ResourcePayload.Of, ResourcePayload.Refused);

    /// <summary>Takes the resource out of service without deleting it.</summary>
    [Operation<ArchiveResourceCommand>]
    public static Task<ResourcePayload> ArchiveResourceAsync(
        ArchiveResourceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<ArchiveResourceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ResourcePayload.Of, ResourcePayload.Refused);

    [Operation<RestoreResourceCommand>]
    public static Task<ResourcePayload> RestoreResourceAsync(
        RestoreResourceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RestoreResourceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ResourcePayload.Of, ResourcePayload.Refused);

    /// <summary>
    /// Sets where the resource's documentation is read from, and reads it; an empty repository removes it. Follow its
    /// <c>documentation</c> for the read.
    /// </summary>
    [Operation<SetResourceDocumentationSourceCommand>]
    public static Task<ResourcePayload> SetResourceDocumentationSourceAsync(
        SetResourceDocumentationSourceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<SetResourceDocumentationSourceCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ResourcePayload.Of, ResourcePayload.Refused);

    /// <summary>Reads the resource's documentation again. Follow its <c>documentation</c> for the read.</summary>
    [Operation<RefreshResourceDocumentationCommand>]
    public static Task<ResourcePayload> RefreshResourceDocumentationAsync(
        RefreshResourceDocumentationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(host, async () =>
        {
            await mediator.SendAsync<RefreshResourceDocumentationCommand, Guid>(input, cancellationToken);
            return await Reread(input.Id, mediator, cancellationToken);
        }, ResourcePayload.Of, ResourcePayload.Refused);

    private static async Task<ResourceModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetResourceByIdQuery, ResourceModel?>(
            new GetResourceByIdQuery(id), cancellationToken);
}

public sealed record ResourcePayload(ResourceModel? Resource, IReadOnlyList<IMutationError> Errors) : IPayload
{
    internal static ResourcePayload Of(ResourceModel? resource) => new(resource, []);

    internal static ResourcePayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
