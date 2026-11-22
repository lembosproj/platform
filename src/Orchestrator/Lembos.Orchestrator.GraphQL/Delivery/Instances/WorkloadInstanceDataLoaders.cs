using Lembos.Orchestrator.Application.Delivery.Instances;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

internal static class WorkloadInstanceDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, WorkloadInstanceModel>> GetWorkloadInstanceByIdAsync(
        IReadOnlyList<Guid> keys,
        IWorkloadInstanceReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);
}
