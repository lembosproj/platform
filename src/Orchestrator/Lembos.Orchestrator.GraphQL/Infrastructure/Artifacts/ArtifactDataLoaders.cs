using Lembos.Orchestrator.Application.Infrastructure.Artifacts;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Artifacts;

internal static class ArtifactDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, ArtifactModel>> GetArtifactByIdAsync(
        IReadOnlyList<Guid> keys,
        IArtifactReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);
}
