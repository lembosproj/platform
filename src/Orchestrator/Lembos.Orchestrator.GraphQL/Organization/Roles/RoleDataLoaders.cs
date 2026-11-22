using Lembos.Orchestrator.Application.Organization.Roles;

namespace Lembos.Orchestrator.GraphQL.Organization.Roles;

internal static class RoleDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, RoleModel>> GetRoleByIdAsync(
        IReadOnlyList<Guid> keys,
        IRoleReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);
}
