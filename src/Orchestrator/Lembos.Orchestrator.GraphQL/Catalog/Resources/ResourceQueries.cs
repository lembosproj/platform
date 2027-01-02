using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Resources;

[QueryType]
public static partial class ResourceQueries
{
    [Operation<GetResourceByIdQuery>]
    public static async Task<ResourceModel?> GetResourceAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetResourceByIdQuery, ResourceModel?>(
            new GetResourceByIdQuery(id), cancellationToken);

    /// <summary>
    /// One resource by its qualified name, <c>namespace/name</c>. A bare name means the default namespace.
    /// </summary>
    [Operation<GetResourceByNameQuery>]
    public static async Task<ResourceModel?> GetResourceByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetResourceByNameQuery, ResourceModel?>(
            new GetResourceByNameQuery(name), cancellationToken);

    [Operation<ListResourcesQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<ResourceModel>> GetResourcesAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListResourcesFilter), nameof(ListResourcesFilter.Status))] string? status = null,
        Guid? softwareSystemId = null,
        Guid? blueprintId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListResourcesQuery, Page<ResourceModel>>(
            new ListResourcesQuery(
                new ListResourcesFilter(search, status, softwareSystemId, blueprintId, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<ResourceModel>(page);
    }
}
