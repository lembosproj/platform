using Lembos.Orchestrator.Application.Catalog.SoftwareSystems;

namespace Lembos.Orchestrator.GraphQL.Catalog.SoftwareSystems;

internal static class SoftwareSystemDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, SoftwareSystemModel>> GetSoftwareSystemByIdAsync(
        IReadOnlyList<Guid> keys,
        ISoftwareSystemReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);
}
