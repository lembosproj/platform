using Lembos.Orchestrator.Application.Governance.Policies;

namespace Lembos.Orchestrator.GraphQL.Governance.Policies;

internal static class PolicyDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, PolicyModel>> GetPolicyByIdAsync(
        IReadOnlyList<Guid> keys,
        IPolicyReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<ILookup<Guid, PolicyVersionDto>> GetVersionsByPolicyIdAsync(
        IReadOnlyList<Guid> keys,
        IPolicyReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetVersionsForPoliciesAsync(keys, cancellationToken);
}
