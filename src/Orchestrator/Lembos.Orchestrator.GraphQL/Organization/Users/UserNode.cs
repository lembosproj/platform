using DispatchR;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Organization.Roles;

namespace Lembos.Orchestrator.GraphQL.Organization.Users;

/// <remarks>
/// Roles and groups resolve in two batched steps: ids for the whole page, then a load by id. So a caller gets a full
/// <c>Role</c> or <c>Group</c> to traverse.
/// </remarks>
[ObjectType<UserModel>]
public static partial class UserNode
{
    [FieldPermission(PermissionNames.OrganizationRolesRead)]
    public static async Task<IReadOnlyList<RoleModel>> GetRolesAsync(
        [Parent] UserModel user,
        IRolesByUserIdDataLoader rolesByUserId,
        IRoleByIdDataLoader roleById,
        CancellationToken cancellationToken)
    {
        var assigned = await rolesByUserId.LoadAsync(user.Id, cancellationToken) ?? [];

        if (assigned.Length == 0)
            return [];

        var roles = await roleById.LoadRequiredAsync([.. assigned.Select(role => role.Id)], cancellationToken);
        return [.. roles];
    }

    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<IReadOnlyList<GroupModel>> GetGroupsAsync(
        [Parent] UserModel user,
        IGroupsByUserIdDataLoader groupsByUserId,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken)
    {
        var memberships = await groupsByUserId.LoadAsync(user.Id, cancellationToken) ?? [];

        if (memberships.Length == 0)
            return [];

        var groups = await groupById.LoadRequiredAsync(
            [.. memberships.Select(group => group.Id)], cancellationToken);

        return [.. groups];
    }

    /// <summary>Every permission this user holds, across their active roles, without duplicates.</summary>
    /// <remarks>
    /// Dispatched, not derived from <c>roles</c>, so the rule that leaves out archived roles has one definition.
    /// </remarks>
    [Operation<GetUserPermissionsQuery>]
    public static async Task<IReadOnlyList<string>> GetEffectivePermissionsAsync(
        [Parent] UserModel user,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetUserPermissionsQuery, IReadOnlyList<string>>(
            new GetUserPermissionsQuery(user.Id), cancellationToken);
}
