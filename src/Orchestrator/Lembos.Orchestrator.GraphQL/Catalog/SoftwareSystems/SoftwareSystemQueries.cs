using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.SoftwareSystems;

[QueryType]
public static partial class SoftwareSystemQueries
{
    [Operation<GetSoftwareSystemByIdQuery>]
    public static async Task<SoftwareSystemModel?> GetSoftwareSystemAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetSoftwareSystemByIdQuery, SoftwareSystemModel?>(
            new GetSoftwareSystemByIdQuery(id), cancellationToken);

    [Operation<GetSoftwareSystemByNameQuery>]
    public static async Task<SoftwareSystemModel?> GetSoftwareSystemByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetSoftwareSystemByNameQuery, SoftwareSystemModel?>(
            new GetSoftwareSystemByNameQuery(name), cancellationToken);

    [Operation<ListSoftwareSystemsQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use softwareSystemsConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<SoftwareSystemModel>> GetSoftwareSystemsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        Guid? businessDomainId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListSoftwareSystemsQuery, PagedResult<SoftwareSystemModel>>(
            new ListSoftwareSystemsQuery(search, status, businessDomainId, page, pageSize, ownerIds),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>softwareSystems</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListSoftwareSystemsPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<SoftwareSystemModel>> GetSoftwareSystemsConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        Guid? businessDomainId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListSoftwareSystemsPageQuery, Page<SoftwareSystemModel>>(
            new ListSoftwareSystemsPageQuery(
                new ListSoftwareSystemsQuery(search, status, businessDomainId, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<SoftwareSystemModel>(page);
    }
}
