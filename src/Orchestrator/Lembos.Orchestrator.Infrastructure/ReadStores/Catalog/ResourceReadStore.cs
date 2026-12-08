using GreenDonut.Data;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;

internal sealed class ResourceReadStore(OrchestratorDbContext context) : IResourceReadStore
{
    public async Task<ResourceModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(resource => resource.Id == id, ct));

    public async Task<ResourceModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(
            resource => resource.Name.Namespace == name.Namespace && resource.Name.Name == name.Name, ct));

    public async Task<IReadOnlyDictionary<Guid, ResourceModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var resources = await Detailed().Where(resource => ids.Contains(resource.Id)).ToListAsync(ct);
        return resources.ToDictionary(resource => resource.Id, resource => Map(resource)!);
    }

    public async Task<PagedResult<ResourceModel>> ListAsync(
        ListResourcesQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var items = await source.Skip(skip).Take(pageSize).ToListAsync(ct);

        return new PagedResult<ResourceModel>([.. items.Select(resource => Map(resource)!)], page, pageSize, total);
    }

    public async Task<Page<ResourceModel>> ListPageAsync(
        ListResourcesQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, resource => Map(resource));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<Resource> Listed(ListResourcesQuery query)
    {
        var source = context.Resources.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(resource =>
                resource.Name.Name.Contains(term) ||
                resource.Name.Namespace.Contains(term) ||
                (resource.Metadata.Description != null && resource.Metadata.Description.Contains(term)));
        }

        if (Enum.TryParse<ResourceStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(resource => resource.Status == status);
        if (query.SoftwareSystemId is { } systemId)
            source = source.Where(resource => resource.SoftwareSystemId == systemId);
        if (query.BlueprintId is { } blueprintId)
            source = source.Where(resource => resource.BlueprintId == blueprintId);
        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } resourceOwners)
            source = source.Where(resource => resourceOwners.Contains(resource.OwnerId));

        return source
            .Include(resource => resource.CreatedBy)
            .Include(resource => resource.LastModifiedBy)
            .OrderBy(resource => resource.Name.Namespace)
            .ThenBy(resource => resource.Name.Name)
            .ThenBy(resource => resource.Id);
    }

    private IQueryable<Resource> Detailed() =>
        context.Resources.AsNoTracking()
            .Include(resource => resource.CreatedBy)
            .Include(resource => resource.LastModifiedBy);

    private static ResourceModel? Map(Resource? resource) =>
        resource is null ? null : new ResourceModel(
            resource.Id,
            resource.Name.Namespace,
            resource.Name.Name,
            resource.Name.ToString(),
            resource.BlueprintId,
            resource.Status,
            resource.OwnerId,
            resource.SoftwareSystemId,
            ReadStoreMapping.ToDependencies(resource.Dependencies),
            ReadStoreMapping.ToMetadata(resource.Metadata),
            ReadStoreMapping.ToAudit(resource));
}
