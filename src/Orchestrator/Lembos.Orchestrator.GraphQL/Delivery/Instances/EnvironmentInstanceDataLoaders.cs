using Lembos.Orchestrator.Application.Delivery.Instances;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

internal static class EnvironmentInstanceDataLoaders
{
    [DataLoader]
    internal static async Task<ILookup<Guid, SlotInstanceModel>> GetInstancesByEnvironmentIdAsync(
        IReadOnlyList<Guid> keys,
        IEnvironmentInstanceReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetForEnvironmentsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, FoundationInstanceModel>> GetFoundationByEnvironmentIdAsync(
        IReadOnlyList<Guid> keys,
        IEnvironmentInstanceReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetFoundationsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, SlotInstanceModel>>
        GetEnvironmentInstanceByIdAsync(
            IReadOnlyList<Guid> keys,
            IEnvironmentInstanceReadStore store,
            CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);
}
