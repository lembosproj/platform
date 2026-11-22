using Lembos.Orchestrator.Application.Organization.ServiceAccounts;

namespace Lembos.Orchestrator.GraphQL.Organization.ServiceAccounts;

internal static class ServiceAccountDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, ServiceAccountModel>> GetServiceAccountByIdAsync(
        IReadOnlyList<Guid> keys,
        IServiceAccountReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<ILookup<Guid, ServiceAccountRoleDto>> GetRolesByServiceAccountIdAsync(
        IReadOnlyList<Guid> keys,
        IServiceAccountReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetRolesForAccountsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<ILookup<Guid, ServiceAccountScopeDto>> GetScopesByServiceAccountIdAsync(
        IReadOnlyList<Guid> keys,
        IServiceAccountReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetScopesForAccountsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, int>> GetScopeCountByServiceAccountIdAsync(
        IReadOnlyList<Guid> keys,
        IServiceAccountReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetScopeCountsForAccountsAsync(keys, cancellationToken);
}
