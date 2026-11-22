using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;

namespace Lembos.Orchestrator.GraphQL.Delivery.Environments;

internal static class EnvironmentDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, EnvironmentModel>> GetEnvironmentByIdAsync(
        IReadOnlyList<Guid> keys,
        IEnvironmentReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<ILookup<Guid, EnvironmentVersionDto>> GetVersionsByEnvironmentIdAsync(
        IReadOnlyList<Guid> keys,
        IEnvironmentReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetVersionsForEnvironmentsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, string>> GetEnvironmentVersionTagByIdAsync(
        IReadOnlyList<Guid> keys,
        IEnvironmentReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetVersionTagsAsync(keys, cancellationToken);

    /// <summary>The levels whose current deployment was built from each environment version.</summary>
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, EnvironmentVersionUseDto>> GetLevelsBuiltFromEnvironmentVersionAsync(
        IReadOnlyList<Guid> keys,
        IEnvironmentInstanceReadStore store,
        CancellationToken cancellationToken) =>
        await store.CountBuiltFromVersionsAsync(keys, cancellationToken);
}
