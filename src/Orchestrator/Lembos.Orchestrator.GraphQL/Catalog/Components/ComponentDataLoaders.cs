using Lembos.Orchestrator.Application.Catalog.Components;

namespace Lembos.Orchestrator.GraphQL.Catalog.Components;

internal static class ComponentDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, ComponentModel>> GetComponentByIdAsync(
        IReadOnlyList<Guid> keys,
        IComponentReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);
}
