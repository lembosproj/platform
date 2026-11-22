using DispatchR;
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
}
