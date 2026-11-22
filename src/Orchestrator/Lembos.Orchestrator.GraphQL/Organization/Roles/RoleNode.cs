using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Organization.Roles;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Roles;

/// <remarks>
/// Computed, not batched, because <c>Permissions</c> is a column on the role's own row.
/// </remarks>
[ObjectType<RoleModel>]
public static partial class RoleNode
{
    [FieldPermission(PermissionNames.OrganizationRolesRead)]
    public static int GetPermissionCount([Parent] RoleModel role) => role.Permissions.Count;

    /// <summary>
    /// Whether the role grants an internal permission. Only the platform's own service accounts may hold one, so the
    /// role cannot be given to a person.
    /// </summary>
    [FieldPermission(PermissionNames.OrganizationRolesRead)]
    public static bool GetMachineOnly([Parent] RoleModel role) =>
        role.Permissions.Any(Permission.IsInternalValue);
}
