using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;

/// <summary>
/// Carries the permission set as well as the name, because the permissions are what a role is. Without them, the next
/// entry on the trail would be a permission change from an unknown starting point.
/// </summary>
public record RoleCreatedDomainEvent(
    Guid RoleId,
    string RoleName,
    bool IsBuiltIn,
    IReadOnlyList<string> Permissions) : IDomainEvent
{
    public Guid EntityId => RoleId;
    public string EntityType => OrganizationEntityTypes.Role;
    public string EventName => "role-created";

    public string Describe() => IsBuiltIn
            ? $"Created as {RoleName}, built in, granting {Count(Permissions.Count, "permission")}"
            : $"Created as {RoleName}, granting {Count(Permissions.Count, "permission")}";
}

// A role's permission set is carried as JWT claims the Identity Server issues, so changing it here leaves
// every existing token stale until Identity is told. That sync is a cross-service effect and therefore a
// Temporal workflow, per ADR007 — not something a handler can do inline and call consistent.
public record RolePermissionsChangedDomainEvent(
    Guid RoleId,
    string RoleName,
    IReadOnlyList<string> Permissions) : IDomainEvent
{
    public Guid EntityId => RoleId;
    public string EntityType => OrganizationEntityTypes.Role;
    public string EventName => "role-permissions-changed";

    public string Describe() => $"Permissions replaced; it now grants {Count(Permissions.Count, "permission")}";
}

/// <summary>
/// Identity keeps its own copy of the name, because role membership there is by name. A rename that stopped at this
/// service would leave the two with different names for one role.
/// </summary>
public record RoleRenamedDomainEvent(
    Guid RoleId,
    string RoleName,
    Guid? RenamedById) : IDomainEvent
{
    public Guid EntityId => RoleId;
    public string EntityType => OrganizationEntityTypes.Role;
    public string EventName => "role-renamed";

    public string Describe() => $"Renamed to {RoleName}";
}

// ── Status transitions ──
// Archiving a role withdraws whatever its permissions granted, so it belongs in the
// audit trail for the same reason a permission change does.

public record RoleArchivedDomainEvent(
    Guid RoleId,
    string RoleName,
    Guid? ArchivedById) : IDomainEvent
{
    public Guid EntityId => RoleId;
    public string EntityType => OrganizationEntityTypes.Role;
    public string EventName => "role-archived";

    public string Describe() => "Archived, withdrawing what it granted";
}

public record RoleRestoredDomainEvent(
    Guid RoleId,
    string RoleName,
    Guid? RestoredById) : IDomainEvent
{
    public Guid EntityId => RoleId;
    public string EntityType => OrganizationEntityTypes.Role;
    public string EventName => "role-restored";

    public string Describe() => "Restored from the archive";
}

public record RoleDescriptionChangedDomainEvent(
    Guid RoleId,
    string RoleName) : IDomainEvent
{
    public Guid EntityId => RoleId;
    public string EntityType => OrganizationEntityTypes.Role;
    public string EventName => "role-description-changed";

    public string Describe() => "Description changed";
}

/// <summary>Identity took the role's latest change, so the tokens it issues to its holders now carry it.</summary>
/// <remarks>
/// Mapped to no workflow, for the same reason as <see cref="Users.UserAccessSyncedDomainEvent"/>. It is announced on
/// the role, which every holder's open Portal follows.
/// </remarks>
public record RoleAccessSyncedDomainEvent(Guid RoleId, string RoleName, long ConcurrencyToken) : IDomainEvent
{
    public Guid EntityId => RoleId;
    public string EntityType => OrganizationEntityTypes.Role;
    public string EventName => "role-access-synced";

    public string Describe() => "Changes reached sign-in";
}
