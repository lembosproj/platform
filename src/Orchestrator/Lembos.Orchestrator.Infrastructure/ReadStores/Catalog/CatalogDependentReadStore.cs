using Lembos.Orchestrator.Application.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;

/// <summary>The dependency edges, read from the target's end.</summary>
/// <remarks>
/// Every component's and resource's declaration is read whole and the edges are matched here, because the
/// declarations are a converted JSON column (ADR008) that SQL cannot open. A catalogue is hundreds of rows, read once
/// per page through the DataLoader. At tens of thousands, the column would need to become indexed <c>jsonb</c>.
/// </remarks>
internal sealed class CatalogDependentReadStore(OrchestratorDbContext context) : ICatalogDependentReadStore
{
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<CatalogDependentDto>>> GetDependentsAsync(
        IReadOnlyList<Guid> targetIds,
        CancellationToken ct = default)
    {
        var wanted = targetIds.ToHashSet();

        if (wanted.Count == 0)
            return new Dictionary<Guid, IReadOnlyList<CatalogDependentDto>>();

        var components = await context.Components.AsNoTracking().ToListAsync(ct);
        var resources = await context.Resources.AsNoTracking().ToListAsync(ct);

        var edges = components
            .SelectMany(component => Edges(
                component.Id, "component", component.Name.ToString(), component.Status.ToString(), component.Dependencies))
            .Concat(resources.SelectMany(resource => Edges(
                resource.Id, "resource", resource.Name.ToString(), resource.Status.ToString(), resource.Dependencies)))
            .Where(edge => wanted.Contains(edge.TargetId))
            .OrderBy(edge => edge.SourceQualifiedName, StringComparer.Ordinal)
            .ToList();

        return edges
            .GroupBy(edge => edge.TargetId)
            .ToDictionary(group => group.Key, IReadOnlyList<CatalogDependentDto> (group) => [.. group]);
    }

    private static IEnumerable<CatalogDependentDto> Edges(
        Guid sourceId,
        string sourceType,
        string sourceName,
        string sourceStatus,
        IEnumerable<CatalogDependency> dependencies) =>
        dependencies.Select(dependency => new CatalogDependentDto(
            sourceId, sourceType, sourceName, sourceStatus, dependency.Type.ToString(), dependency.Target.Id));
}
