using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.ExecutionTargets;

internal static class ExecutionTargetDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, ExecutionTargetModel>> GetExecutionTargetByIdAsync(
        IReadOnlyList<Guid> keys,
        IExecutionTargetReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);
}
