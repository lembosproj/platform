using DispatchR;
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
}
