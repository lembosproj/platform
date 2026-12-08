using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Catalog.Apis;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.Apis;

/// <remarks>
/// Flat root fields rather than a <c>catalog</c> namespace object. GraphQL runs only top-level mutation fields one
/// after another, so nested mutations would run at the same time. Queries take the same shape, and the Module
/// reaches the schema as a <c>@tag</c>.
/// </remarks>
[QueryType]
public static partial class ApiQueries
{
    [Operation<GetApiByIdQuery>]
    public static async Task<ApiModel?> GetApiAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetApiByIdQuery, ApiModel?>(new GetApiByIdQuery(id), cancellationToken);

    /// <summary>
    /// One Api by its qualified name, <c>namespace/name</c>. A bare name means the default namespace.
    /// </summary>
    [Operation<GetApiByNameQuery>]
    public static async Task<ApiModel?> GetApiByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetApiByNameQuery, ApiModel?>(new GetApiByNameQuery(name), cancellationToken);

    /// <summary>Every Api matching the filters, ordered by namespace and then name.</summary>
    [Operation<ListApisQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use apisConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<ApiModel>> GetApisAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        string? type = null,
        string? lifecycle = null,
        Guid? softwareSystemId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListApisQuery, Application.Common.PagedResult<ApiModel>>(
            new ListApisQuery(search, status, type, lifecycle, softwareSystemId, page, pageSize, OwnerIds: ownerIds),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>apis</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListApisPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<ApiModel>> GetApisConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        string? type = null,
        string? lifecycle = null,
        Guid? softwareSystemId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListApisPageQuery, Page<ApiModel>>(
            new ListApisPageQuery(
                new ListApisQuery(search, status, type, lifecycle, softwareSystemId, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<ApiModel>(page);
    }
}
