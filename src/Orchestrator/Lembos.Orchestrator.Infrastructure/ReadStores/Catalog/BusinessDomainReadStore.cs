using GreenDonut.Data;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Catalog.BusinessDomains;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;

internal sealed class BusinessDomainReadStore(OrchestratorDbContext context) : IBusinessDomainReadStore
{
    public async Task<BusinessDomainModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(domain => domain.Id == id, ct));

    public async Task<BusinessDomainModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(
            domain => domain.Name.Namespace == name.Namespace && domain.Name.Name == name.Name, ct));

    public async Task<IReadOnlyDictionary<Guid, BusinessDomainModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var domains = await Detailed().Where(domain => ids.Contains(domain.Id)).ToListAsync(ct);
        return domains.ToDictionary(domain => domain.Id, domain => Map(domain)!);
    }

    public async Task<PagedResult<BusinessDomainModel>> ListAsync(
        ListBusinessDomainsQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var items = await source.Skip(skip).Take(pageSize).ToListAsync(ct);

        return new PagedResult<BusinessDomainModel>([.. items.Select(domain => Map(domain)!)], page, pageSize, total);
    }

    public async Task<Page<BusinessDomainModel>> ListPageAsync(
        ListBusinessDomainsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, domain => Map(domain));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<BusinessDomain> Listed(ListBusinessDomainsQuery query)
    {
        var source = context.BusinessDomains.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(domain =>
                domain.Name.Name.Contains(term) ||
                domain.Name.Namespace.Contains(term) ||
                (domain.Metadata.Description != null && domain.Metadata.Description.Contains(term)));
        }

        if (Enum.TryParse<BusinessDomainStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(domain => domain.Status == status);
        if (Enum.TryParse<BusinessDomainType>(query.Type, ignoreCase: true, out var type))
            source = source.Where(domain => domain.Type == type);
        if (query.ParentBusinessDomainId is { } parentId)
            source = source.Where(domain => domain.ParentBusinessDomainId == parentId);

        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } owners)
            source = source.Where(domain => owners.Contains(domain.OwnerId));

        // Counted before paging so TotalCount describes the filter, not the page.
        return source
            .Include(domain => domain.CreatedBy)
            .Include(domain => domain.LastModifiedBy)
            .OrderBy(domain => domain.Name.Namespace).ThenBy(domain => domain.Name.Name).ThenBy(domain => domain.Id);
    }

    private IQueryable<BusinessDomain> Detailed() =>
        context.BusinessDomains.AsNoTracking()
            .Include(domain => domain.CreatedBy)
            .Include(domain => domain.LastModifiedBy);

    private static BusinessDomainModel? Map(BusinessDomain? domain) =>
        domain is null ? null : new BusinessDomainModel(
            domain.Id,
            domain.Name.Namespace,
            domain.Name.Name,
            domain.Name.ToString(),
            domain.Type,
            domain.Status,
            domain.OwnerId,
            domain.ParentBusinessDomainId,
            ReadStoreMapping.ToMetadata(domain.Metadata),
            ReadStoreMapping.ToAudit(domain));
}
