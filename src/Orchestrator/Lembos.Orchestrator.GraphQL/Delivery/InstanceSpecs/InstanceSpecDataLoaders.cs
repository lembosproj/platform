using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

namespace Lembos.Orchestrator.GraphQL.Delivery.InstanceSpecs;

internal static class InstanceSpecDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, InstanceSpecModel>> GetInstanceSpecByIdAsync(
        IReadOnlyList<Guid> keys,
        IInstanceSpecReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<ILookup<Guid, InstanceSpecVersionDto>> GetVersionsByInstanceSpecIdAsync(
        IReadOnlyList<Guid> keys,
        IInstanceSpecReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetVersionsForInstanceSpecsAsync(keys, cancellationToken);

    /// <summary>Versions by their own ids, whichever spec holds them.</summary>
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, InstanceSpecVersionDto>> GetInstanceSpecVersionByIdAsync(
        IReadOnlyList<Guid> keys,
        IInstanceSpecReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetVersionsByIdsAsync(keys, cancellationToken);

    /// <summary>How many placements run each spec version now.</summary>
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, int>> GetPlacementsRunningSpecVersionAsync(
        IReadOnlyList<Guid> keys,
        IWorkloadInstanceReadStore store,
        CancellationToken cancellationToken) =>
        await store.CountRunningSpecVersionsAsync(keys, cancellationToken);
}
