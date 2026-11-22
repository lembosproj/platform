using Lembos.Orchestrator.Application.Catalog.Resources;

namespace Lembos.Orchestrator.GraphQL.Catalog.Resources;

internal static class ResourceDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, ResourceModel>> GetResourceByIdAsync(
        IReadOnlyList<Guid> keys,
        IResourceReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);
}
