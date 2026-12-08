using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Common;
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

    [Operation<GetResourceByNameQuery>]
    public static async Task<ResourceModel?> GetResourceByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetResourceByNameQuery, ResourceModel?>(
            new GetResourceByNameQuery(name), cancellationToken);

    [Operation<ListResourcesQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use resourcesConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<ResourceModel>> GetResourcesAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        Guid? softwareSystemId = null,
        Guid? blueprintId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListResourcesQuery, PagedResult<ResourceModel>>(
            new ListResourcesQuery(search, status, softwareSystemId, blueprintId, page, pageSize, ownerIds),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>resources</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListResourcesPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<ResourceModel>> GetResourcesConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        Guid? softwareSystemId = null,
        Guid? blueprintId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListResourcesPageQuery, Page<ResourceModel>>(
            new ListResourcesPageQuery(
                new ListResourcesQuery(search, status, softwareSystemId, blueprintId, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<ResourceModel>(page);
    }
}
