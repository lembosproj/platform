using DispatchR;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Resources;

/// <remarks>Every mutation returns the resource, re-read by the input's id (see ADR009).</remarks>
[MutationType]
public static partial class ResourceMutations
{
    [Operation<CreateResourceCommand>]
    public static async Task<ResourceModel?> CreateResourceAsync(
        CreateResourceCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        var id = await mediator.SendAsync<CreateResourceCommand, Guid>(input, cancellationToken);
        return await Reread(id, mediator, cancellationToken);
    }

    [Operation<RenameResourceCommand>]
    public static async Task<ResourceModel?> RenameResourceAsync(
        RenameResourceCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RenameResourceCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Replaces the description, tags and links in one write.</summary>
    [Operation<UpdateResourceMetadataCommand>]
    public static async Task<ResourceModel?> UpdateResourceMetadataAsync(
        UpdateResourceMetadataCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<UpdateResourceMetadataCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeResourceOwnerCommand>]
    public static async Task<ResourceModel?> ChangeResourceOwnerAsync(
        ChangeResourceOwnerCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeResourceOwnerCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeResourceBlueprintCommand>]
    public static async Task<ResourceModel?> ChangeResourceBlueprintAsync(
        ChangeResourceBlueprintCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeResourceBlueprintCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ChangeResourceSoftwareSystemCommand>]
    public static async Task<ResourceModel?> ChangeResourceSoftwareSystemAsync(
        ChangeResourceSoftwareSystemCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ChangeResourceSoftwareSystemCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<ReplaceResourceDependenciesCommand>]
    public static async Task<ResourceModel?> ReplaceResourceDependenciesAsync(
        ReplaceResourceDependenciesCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ReplaceResourceDependenciesCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    /// <summary>Takes the resource out of service without deleting it.</summary>
    [Operation<ArchiveResourceCommand>]
    public static async Task<ResourceModel?> ArchiveResourceAsync(
        ArchiveResourceCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<ArchiveResourceCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }

    [Operation<RestoreResourceCommand>]
    public static async Task<ResourceModel?> RestoreResourceAsync(
        RestoreResourceCommand input,
        IMediator mediator,
        CancellationToken cancellationToken)
    {
        await mediator.SendAsync<RestoreResourceCommand, Guid>(input, cancellationToken);
        return await Reread(input.Id, mediator, cancellationToken);
    }
    private static async Task<ResourceModel?> Reread(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetResourceByIdQuery, ResourceModel?>(
            new GetResourceByIdQuery(id), cancellationToken);
}
