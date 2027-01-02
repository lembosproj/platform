using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Common;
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

    /// <summary>
    /// One business domain by its qualified name, <c>namespace/name</c>. A bare name means the default namespace.
    /// </summary>
    [Operation<GetBusinessDomainByNameQuery>]
    public static async Task<BusinessDomainModel?> GetBusinessDomainByNameAsync(
        string name,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetBusinessDomainByNameQuery, BusinessDomainModel?>(
            new GetBusinessDomainByNameQuery(name), cancellationToken);

    [Operation<ListBusinessDomainsQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<BusinessDomainModel>> GetBusinessDomainsAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        string? search = null,
        [AcceptedValues(typeof(ListBusinessDomainsFilter), nameof(ListBusinessDomainsFilter.Status))] string? status = null,
        [AcceptedValues(typeof(ListBusinessDomainsFilter), nameof(ListBusinessDomainsFilter.Type))] string? type = null,
        Guid? parentBusinessDomainId = null,
        IReadOnlyList<Guid>? ownerIds = null)
    {
        var page = await mediator.SendAsync<ListBusinessDomainsQuery, Page<BusinessDomainModel>>(
            new ListBusinessDomainsQuery(
                new ListBusinessDomainsFilter(search, status, type, parentBusinessDomainId, OwnerIds: ownerIds),
                paging),
            cancellationToken);

        return new PageConnection<BusinessDomainModel>(page);
    }
}
