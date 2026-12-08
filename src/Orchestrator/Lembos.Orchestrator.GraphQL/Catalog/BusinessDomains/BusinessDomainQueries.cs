using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Catalog.BusinessDomains;

[QueryType]
public static partial class BusinessDomainQueries
{
    [Operation<GetBusinessDomainByIdQuery>]
    public static async Task<BusinessDomainModel?> GetBusinessDomainAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetBusinessDomainByIdQuery, BusinessDomainModel?>(
            new GetBusinessDomainByIdQuery(id), cancellationToken);

    [Operation<GetBusinessDomainByNameQuery>]
    public static async Task<BusinessDomainModel?> GetBusinessDomainByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetBusinessDomainByNameQuery, BusinessDomainModel?>(
            new GetBusinessDomainByNameQuery(name), cancellationToken);

    [Operation<ListBusinessDomainsQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use businessDomainsConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<BusinessDomainModel>> GetBusinessDomainsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        string? search = null,
        string? status = null,
        string? type = null,
        Guid? parentBusinessDomainId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListBusinessDomainsQuery, PagedResult<BusinessDomainModel>>(
            new ListBusinessDomainsQuery(search, status, type, parentBusinessDomainId, page, pageSize, OwnerIds: ownerIds),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>businessDomains</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListBusinessDomainsPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<BusinessDomainModel>> GetBusinessDomainsConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        string? status = null,
        string? type = null,
        Guid? parentBusinessDomainId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListBusinessDomainsPageQuery, Page<BusinessDomainModel>>(
            new ListBusinessDomainsPageQuery(
                new ListBusinessDomainsQuery(search, status, type, parentBusinessDomainId, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<BusinessDomainModel>(page);
    }
}
