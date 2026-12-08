using GreenDonut.Data;
using Lembos.Core.Catalog;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;

internal sealed class ComponentReadStore(OrchestratorDbContext context) : IComponentReadStore
{
    public async Task<ComponentModel?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(component => component.Id == id, ct));

    public async Task<ComponentModel?> GetByNameAsync(QualifiedName name, CancellationToken ct = default) =>
        Map(await Detailed().FirstOrDefaultAsync(
            component => component.Name.Namespace == name.Namespace && component.Name.Name == name.Name, ct));

    public async Task<IReadOnlyDictionary<Guid, ComponentModel>> GetByIdsAsync(
        IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        var components = await Detailed().Where(component => ids.Contains(component.Id)).ToListAsync(ct);
        return components.ToDictionary(component => component.Id, component => Map(component)!);
    }

    public async Task<PagedResult<ComponentModel>> ListAsync(
        ListComponentsQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var items = await source.Skip(skip).Take(pageSize).ToListAsync(ct);

        return new PagedResult<ComponentModel>([.. items.Select(component => Map(component)!)], page, pageSize, total);
    }

    public async Task<Page<ComponentModel>> ListPageAsync(
        ListComponentsQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, component => Map(component));
    }

    /// <summary>The rows <paramref name="query"/> asks for, ordered as both reads page them.</summary>
    private IQueryable<Component> Listed(ListComponentsQuery query)
    {
        var source = context.Components.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(component =>
                component.Name.Name.Contains(term) ||
                component.Name.Namespace.Contains(term) ||
                (component.Metadata.Description != null && component.Metadata.Description.Contains(term)));
        }

        if (Enum.TryParse<ComponentStatus>(query.Status, ignoreCase: true, out var status))
            source = source.Where(component => component.Status == status);
        // Compared as the value object, not as its string: Lifecycle is one converted column, so EF
        // translates equality against a LifecycleStage but has nothing to translate `.Value` into.
        if (LifecycleStage.TryParse(query.Lifecycle, out var lifecycle))
            source = source.Where(component => component.Lifecycle == lifecycle);
        if (query.SoftwareSystemId is { } systemId)
            source = source.Where(component => component.SoftwareSystemId == systemId);
        if (query.BlueprintId is { } blueprintId)
            source = source.Where(component => component.BlueprintId == blueprintId);
        if (query.ParentComponentId is { } parentId)
            source = source.Where(component => component.ParentComponentId == parentId);
        // Owned by any of these groups. An empty list matches nothing rather than everything: "mine" for
        // somebody in no group is nothing, and reading it as no filter would hand them the whole platform.
        if (query.OwnerIds is { } componentOwners)
            source = source.Where(component => componentOwners.Contains(component.OwnerId));

        return source
            .Include(component => component.CreatedBy)
            .Include(component => component.LastModifiedBy)
            .OrderBy(component => component.Name.Namespace)
            .ThenBy(component => component.Name.Name)
            .ThenBy(component => component.Id);
    }

    private IQueryable<Component> Detailed() =>
        context.Components.AsNoTracking()
            .Include(component => component.CreatedBy)
            .Include(component => component.LastModifiedBy);

    private static ComponentModel? Map(Component? component) =>
        component is null ? null : new ComponentModel(
            component.Id,
            component.Name.Namespace,
            component.Name.Name,
            component.Name.ToString(),
            component.BlueprintId,
            component.Lifecycle.Value,
            component.Status,
            component.OwnerId,
            component.SoftwareSystemId,
            component.ParentComponentId,
            ReadStoreMapping.ToDependencies(component.Dependencies),
            ReadStoreMapping.ToMetadata(component.Metadata),
            ReadStoreMapping.ToAudit(component));
}
