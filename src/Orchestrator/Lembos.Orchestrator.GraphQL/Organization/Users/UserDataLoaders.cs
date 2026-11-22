using Lembos.Orchestrator.Application.Organization.Users;

namespace Lembos.Orchestrator.GraphQL.Organization.Users;

internal static class UserDataLoaders
{
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, UserModel>> GetUserByIdAsync(
        IReadOnlyList<Guid> keys,
        IUserReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetByIdsAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<ILookup<Guid, UserRoleDto>> GetRolesByUserIdAsync(
        IReadOnlyList<Guid> keys,
        IUserReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetRolesForUsersAsync(keys, cancellationToken);

    [DataLoader]
    internal static async Task<ILookup<Guid, UserGroupDto>> GetGroupsByUserIdAsync(
        IReadOnlyList<Guid> keys,
        IUserReadStore store,
        CancellationToken cancellationToken) =>
        await store.GetGroupsForUsersAsync(keys, cancellationToken);
}
