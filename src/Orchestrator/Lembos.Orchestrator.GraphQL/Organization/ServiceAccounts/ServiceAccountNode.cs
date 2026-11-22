using DispatchR;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.Application.Organization.ServiceAccounts;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Organization.Roles;

namespace Lembos.Orchestrator.GraphQL.Organization.ServiceAccounts;

/// <remarks>
/// <c>scopes</c> is not resolved to a <c>Group</c>. A grant whose group was deleted must still read back, so that it
/// can be seen and revoked. So the scope keeps its own shape, with a nullable name.
/// </remarks>
[ObjectType<ServiceAccountModel>]
public static partial class ServiceAccountNode
{
    [FieldPermission(PermissionNames.OrganizationRolesRead)]
    public static async Task<IReadOnlyList<RoleModel>> GetRolesAsync(
        [Parent] ServiceAccountModel account,
        IRolesByServiceAccountIdDataLoader rolesByAccountId,
        IRoleByIdDataLoader roleById,
        CancellationToken cancellationToken)
    {
        var assigned = await rolesByAccountId.LoadAsync(account.Id, cancellationToken) ?? [];

        if (assigned.Length == 0)
            return [];

        var roles = await roleById.LoadRequiredAsync([.. assigned.Select(role => role.Id)], cancellationToken);
        return [.. roles];
    }

    /// <summary>The team that created the account. Null for a declared account.</summary>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerGroupAsync(
        [Parent] ServiceAccountModel account,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        account.OwnerGroupId is { } ownerId ? await groupById.LoadAsync(ownerId, cancellationToken) : null;

    /// <summary>The group subtrees this account may act in. Empty means it reaches nothing.</summary>
    [FieldPermission(PermissionNames.OrganizationServiceAccountsRead)]
    public static async Task<IReadOnlyList<ServiceAccountScopeDto>> GetScopesAsync(
        [Parent] ServiceAccountModel account,
        IScopesByServiceAccountIdDataLoader scopesByAccountId,
        CancellationToken cancellationToken) =>
        await scopesByAccountId.LoadAsync(account.Id, cancellationToken) ?? [];

    /// <summary>Every permission this account holds, across its active roles.</summary>
    /// <remarks>
    /// Dispatched, not derived from <c>roles</c>, so the rule that leaves out archived roles has one definition.
    /// </remarks>
    [Operation<GetServiceAccountPermissionsQuery>]
    public static async Task<IReadOnlyList<string>> GetEffectivePermissionsAsync(
        [Parent] ServiceAccountModel account,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetServiceAccountPermissionsQuery, IReadOnlyList<string>>(
            new GetServiceAccountPermissionsQuery(account.Id), cancellationToken);

    [FieldPermission(PermissionNames.OrganizationServiceAccountsRead)]
    public static async Task<int> GetScopeCountAsync(
        [Parent] ServiceAccountModel account,
        IScopeCountByServiceAccountIdDataLoader scopeCountByAccountId,
        CancellationToken cancellationToken) =>
        await scopeCountByAccountId.LoadAsync(account.Id, cancellationToken);
}
