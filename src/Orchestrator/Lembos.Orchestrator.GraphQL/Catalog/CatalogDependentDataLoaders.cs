using Lembos.Orchestrator.Application.Catalog;

namespace Lembos.Orchestrator.GraphQL.Catalog;

/// <summary>Batched reverse-dependency lookups: who depends on each target.</summary>
internal static class CatalogDependentDataLoaders
{
    [DataLoader]
    internal static async Task<ILookup<Guid, CatalogDependentDto>> GetDependentsByTargetIdAsync(
        IReadOnlyList<Guid> keys,
        ICatalogDependentReadStore store,
        CancellationToken cancellationToken)
    {
        var dependents = await store.GetDependentsAsync(keys, cancellationToken);

        return dependents
            .SelectMany(entry => entry.Value)
            .ToLookup(dependent => dependent.TargetId);
    }
}
