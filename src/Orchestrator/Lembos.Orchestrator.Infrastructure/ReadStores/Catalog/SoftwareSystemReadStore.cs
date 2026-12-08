using GreenDonut.Data;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;

internal sealed class SoftwareSystemReadStore(OrchestratorDbContext context) : ISoftwareSystemReadStore
{
    public async Task<SoftwareSystemModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(system => system.Id == id, ct));

    public async Task<SoftwareSystemModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(
            system => system.Name.Namespace == name.Namespace && system.Name.Name == name.Name, ct));

    public async Task<IReadOnlyDictionary<Guid, SoftwareSystemModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var systems = await Detailed().Where(system => ids.Contains(system.Id)).ToListAsync(ct);
        return systems.ToDictionary(system => system.Id, system => Map(system)!);
    }

    public async Task<PagedResult<SoftwareSystemModel>> ListAsync(
        ListSoftwareSystemsQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var items = await source.Skip(skip).Take(pageSize).ToListAsync(ct);

        return new PagedResult<SoftwareSystemModel>([.. items.Select(system => Map(system)!)], page, pageSize, total);
    }

    public async Task<Page<SoftwareSystemModel>> ListPageAsync(
        ListSoftwareSystemsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, system => Map(system));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<SoftwareSystem> Listed(ListSoftwareSystemsQuery query)
    {
        var source = context.SoftwareSystems.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(system =>
                system.Name.Name.Contains(term) ||
                system.Name.Namespace.Contains(term) ||
                (system.Metadata.Description != null && system.Metadata.Description.Contains(term)));
        }

        if (Enum.TryParse<SoftwareSystemStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(system => system.Status == status);
        if (query.BusinessDomainId is { } domainId)
            source = source.Where(system => system.BusinessDomainId == domainId);
        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } systemOwners)
            source = source.Where(system => systemOwners.Contains(system.OwnerId));

        return source
            .Include(system => system.CreatedBy)
            .Include(system => system.LastModifiedBy)
            .OrderBy(system => system.Name.Namespace).ThenBy(system => system.Name.Name).ThenBy(system => system.Id);
    }

    private IQueryable<SoftwareSystem> Detailed() =>
        context.SoftwareSystems.AsNoTracking()
            .Include(system => system.CreatedBy)
            .Include(system => system.LastModifiedBy);

    private static SoftwareSystemModel? Map(SoftwareSystem? system) =>
        system is null ? null : new SoftwareSystemModel(
            system.Id,
            system.Name.Namespace,
            system.Name.Name,
            system.Name.ToString(),
            system.Status,
            system.OwnerId,
            system.BusinessDomainId,
            ReadStoreMapping.ToMetadata(system.Metadata),
            ReadStoreMapping.ToAudit(system));
}
