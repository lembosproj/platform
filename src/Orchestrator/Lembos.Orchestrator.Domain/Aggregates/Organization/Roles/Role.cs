using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;

/// <summary>
/// A platform role that groups permissions. Access is checked through permission claims, never role names. Built-in
/// roles cannot be renamed or archived.
/// </summary>
public class Role : AuditableEntity<Principal>, IAggregateRoot, IArchivable
{
    public string Name { get; private set; } = null!;
    public string? Description { get; private set; }
    public bool IsBuiltIn { get; private set; }
    public RoleStatus Status { get; private set; }

    /// <inheritdoc />
    public bool IsArchived => Status == RoleStatus.Archived;

    // Granted permissions. Permission's constructor is private — only the closed set of
    // static instances in Lembos.Core.Authorization.Permission exists, so a Permission
    // reaching this collection is already known-valid. Nothing here re-validates it.
    private readonly List<Permission> _permissions = [];
    public IReadOnlyCollection<Permission> Permissions => _permissions.AsReadOnly();

    /// <summary>
    /// The concurrency token at which what this role grants last changed, until the role sync confirms that Identity
    /// has taken it. Null when nothing is owed.
    /// </summary>
    public long? PendingAccessConcurrencyToken { get; private set; }

    /// <summary>Whether a change to what this role grants has not yet reached the tokens Identity issues.</summary>
    public bool AwaitsIdentitySync => PendingAccessConcurrencyToken is not null;

    // EF Core
    protected Role()
    {
    }

    public Role(
        string name,
        string? description = null,
        IEnumerable<Permission>? permissions = null,
        Guid? createdById = null)
        : base(createdById)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new OrchestratorDomainException("Role name is required.");

        Name = name;
        Description = description;
        IsBuiltIn = false;
        Status = RoleStatus.Active;

        if (permissions is not null)
            _permissions.AddRange(permissions);

        RaiseDomainEvent(new RoleCreatedDomainEvent(Id, Name, IsBuiltIn, PermissionValues));
    }

    /// <summary>Creates a role with a fixed id, for the built-in roles seeded on startup.</summary>
    public static Role CreateSeeded(
        Guid id,
        string name,
        string? description,
        IEnumerable<Permission> permissions,
        Guid? createdById = null)
    {
        // CreatedAt and ConcurrencyToken come from the base constructor, which is the other half of what
        // delegating buys: they were set by hand here, and a field added to AuditableEntity would have been
        // set for every role except the seeded ones.
        var role = new Role(name, description, permissions, createdById)
        {
            Id = id,
            IsBuiltIn = true
        };

        // Re-raised, because the constructor's event carries the id and the built-in flag as they were
        // before this initializer ran — a generated id and false — and an audit entry naming neither the
        // role that exists nor what it is would be worse than none.
        role.ClearDomainEvents();
        role.RaiseDomainEvent(new RoleCreatedDomainEvent(id, name, IsBuiltIn: true, role.PermissionValues));

        return role;
    }

    /// <summary>
    /// True when the role grants an internal permission, which only the platform's own service accounts may hold.
    /// </summary>
    /// <remarks>
    /// Derived from the permissions rather than stored, so a role cannot claim to be safe for people while it grants
    /// one. Identity filters on the same permissions (see ADR006).
    /// </remarks>
    public bool IsMachineOnly => _permissions.Any(permission => permission.IsInternal);

    /// <summary>The internal permissions on this role, which no person may hold, as the wire spells them.</summary>
    public IReadOnlyList<string> InternalPermissions =>
        [.. _permissions.Where(permission => permission.IsInternal).Select(permission => permission.ToString())];

    private IReadOnlyList<string> PermissionValues =>
        [.. _permissions.Select(permission => permission.ToString())];

    // ── Mutations ──

    public void UpdateName(string name, Guid? modifiedByUserId)
    {
        if (IsBuiltIn)
            throw new OrchestratorDomainException("Built-in roles cannot be renamed.");
        if (string.IsNullOrWhiteSpace(name))
            throw new OrchestratorDomainException("Role name is required.");

        if (string.Equals(Name, name, StringComparison.Ordinal))
            return;

        Name = name;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new RoleRenamedDomainEvent(Id, name, modifiedByUserId));
    }

    public void UpdateDescription(string? description, Guid? modifiedByUserId)
    {
        Description = description;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new RoleDescriptionChangedDomainEvent(Id, Name));
    }

    public void ReplacePermissions(IEnumerable<Permission> permissions, Guid? modifiedByUserId)
    {
        var permissionList = permissions.ToList();

        _permissions.Clear();
        _permissions.AddRange(permissionList);

        Touch(modifiedByUserId);
        AccessChanged();
        RaiseDomainEvent(
            new RolePermissionsChangedDomainEvent(Id, Name, [.. permissionList.Select(p => p.ToString())]));
    }

    public void AddPermission(Permission permission, Guid? modifiedByUserId)
    {
        if (IsBuiltIn)
            throw new OrchestratorDomainException("Built-in role permissions can only be replaced, not added individually.");

        if (_permissions.Contains(permission))
            return;

        _permissions.Add(permission);
        Touch(modifiedByUserId);
        AccessChanged();
        RaiseDomainEvent(
            new RolePermissionsChangedDomainEvent(Id, Name, [.. _permissions.Select(p => p.ToString())]));
    }

    public void RemovePermission(Permission permission, Guid? modifiedByUserId)
    {
        if (IsBuiltIn)
            throw new OrchestratorDomainException("Built-in role permissions can only be replaced, not removed individually.");

        if (!_permissions.Remove(permission))
            return;

        Touch(modifiedByUserId);
        AccessChanged();
        RaiseDomainEvent(
            new RolePermissionsChangedDomainEvent(Id, Name, [.. _permissions.Select(p => p.ToString())]));
    }

    public void Archive(Guid? modifiedByUserId)
    {
        if (IsBuiltIn)
            throw new OrchestratorDomainException("Built-in roles cannot be archived.");
        if (Status == RoleStatus.Archived)
            throw new OrchestratorDomainException($"Role '{Name}' is already archived.");

        Status = RoleStatus.Archived;
        Touch(modifiedByUserId);
        AccessChanged();
        RaiseDomainEvent(new RoleArchivedDomainEvent(Id, Name, modifiedByUserId));
    }

    public void Restore(Guid? modifiedByUserId)
    {
        if (Status != RoleStatus.Archived)
            throw new OrchestratorDomainException($"Role '{Name}' is not archived.");

        Status = RoleStatus.Active;
        Touch(modifiedByUserId);
        AccessChanged();
        RaiseDomainEvent(new RoleRestoredDomainEvent(Id, Name, modifiedByUserId));
    }

    // ── Identity sync ──

    /// <summary>
    /// The role sync reports that Identity took this role as it was at <paramref name="concurrencyToken"/>. Only a
    /// sync that read the change, or a later one, ends the wait. A redelivery finds nothing owed.
    /// </summary>
    public void ConfirmIdentitySynced(long concurrencyToken, Guid? confirmedById)
    {
        if (PendingAccessConcurrencyToken is not { } pending || concurrencyToken < pending)
            return;

        PendingAccessConcurrencyToken = null;
        Touch(confirmedById);
        RaiseDomainEvent(new RoleAccessSyncedDomainEvent(Id, Name, concurrencyToken));
    }

    /// <summary>Records that what this role grants changed at the concurrency token just touched.</summary>
    /// <remarks>
    /// Not for built-in roles. Both services seed them from one declaration and no sync runs for them, so a wait
    /// recorded on each start that reconciles a drifted set would never clear.
    /// </remarks>
    private void AccessChanged()
    {
        if (!IsBuiltIn)
            PendingAccessConcurrencyToken = ConcurrencyToken;
    }
}
