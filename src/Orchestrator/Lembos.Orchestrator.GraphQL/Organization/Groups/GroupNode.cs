using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.Application.Organization.Users;
using Lembos.Orchestrator.GraphQL.Automation.Webhooks;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Users;

namespace Lembos.Orchestrator.GraphQL.Organization.Groups;

/// <remarks>
/// Members resolve in two batched steps: one call gets the ids for the whole page, and a second loads each user
/// through the by-id loader. So a caller gets full <c>User</c> objects to traverse. <c>memberCount</c> has its own
/// batch that counts in SQL, so listing groups with their sizes loads no member rows.
/// </remarks>
[ObjectType<GroupModel>]
public static partial class GroupNode
{
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetParentAsync(
        [Parent] GroupModel group,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        group.ParentGroupId is { } id
            ? await groupById.LoadAsync(id, cancellationToken)
            : null;

    /// <remarks>
    /// Requires the permission to read users, not only groups. A caller who may see the shape of the organisation may
    /// not, for that reason alone, see who is in it.
    /// </remarks>
    [FieldPermission(PermissionNames.OrganizationUsersRead)]
    public static async Task<IReadOnlyList<UserModel>> GetMembersAsync(
        [Parent] GroupModel group,
        IMembersByGroupIdDataLoader membersByGroupId,
        IUserByIdDataLoader userById,
        CancellationToken cancellationToken)
    {
        var members = await membersByGroupId.LoadAsync(group.Id, cancellationToken) ?? [];

        if (members.Length == 0)
            return [];

        var users = await userById.LoadRequiredAsync([.. members.Select(member => member.Id)], cancellationToken);
        return [.. users];
    }

    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<int> GetMemberCountAsync(
        [Parent] GroupModel group,
        IMemberCountByGroupIdDataLoader memberCountByGroupId,
        CancellationToken cancellationToken) =>
        await memberCountByGroupId.LoadAsync(group.Id, cancellationToken);

    [Operation<CountGroupWebhooksQuery>]
    public static async Task<int?> GetWebhookCountAsync(
        [Parent] GroupModel group,
        IWebhookCountByGroupIdDataLoader webhookCountByGroupId,
        CancellationToken cancellationToken) =>
        await webhookCountByGroupId.LoadAsync(group.Id, cancellationToken);
}
