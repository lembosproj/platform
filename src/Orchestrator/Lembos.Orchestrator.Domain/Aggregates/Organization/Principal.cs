using Lembos.Core.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization;

/// <summary>
/// Anything that can act on the platform and be recorded as having acted: a person, or a machine.
/// </summary>
/// <remarks>
/// <c>CreatedById</c> is a real foreign key to this type. A principal carries roles, but group membership stays on
/// <see cref="Users.User"/>: a machine reaches through an explicit grant instead.
/// </remarks>
public abstract class Principal : AuditableEntity<Principal>, IArchivable
{
    public string Name { get; protected set; } = null!;

    public string? Description { get; protected set; }

    public PrincipalStatus Status { get; protected set; }


    /// <inheritdoc />

    public bool IsArchived => Status == PrincipalStatus.Archived;

    // Role assignments (M2M skip navigation). "Since when" and "assigned by" are audit facts carried by the
    // domain event trail rather than duplicated on the relationship itself.
    //
    // Named for EF Core rather than for style: the backing field is discovered by convention from the
    // property name, and anything else makes the model fail to build at design time.
    protected readonly List<Role> _roles = [];
    public virtual IReadOnlyCollection<Role> Roles => _roles.AsReadOnly();

    /// <summary>
    /// Every permission this principal holds across its active roles, as the wire spells them. An archived role stops
    /// granting. The rule is defined here once, for both types of principal.
    /// </summary>
    public IReadOnlyList<string> EffectivePermissions =>
    [
        .. _roles
            .Where(role => role.Status == RoleStatus.Active)
            .SelectMany(role => role.Permissions)
            .Select(permission => permission.ToString())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
    ];

    // EF Core
    protected Principal() { }

    protected Principal(string name, string? description, Guid? createdById, Guid? id = null)
        : base(createdById)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new OrchestratorDomainException("Name is required.");

        // Assigned before any subclass raises its created event, so the event carries the identifier the
        // aggregate is actually stored under rather than a generated one that is then discarded.
        if (id.HasValue) Id = id.Value;

        Name = name;
        Description = description;
    }

    public void UpdateName(string name, Guid? modifiedById)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new OrchestratorDomainException("Name is required.");

        // Nothing to record, and nothing to sync: the value is already what is being asked for. Returning
        // early keeps a no-op rename out of the audit trail and off the trigger table, which matters because
        // a directory sync re-asserts every field it owns on every pass.
        if (string.Equals(Name, name, StringComparison.Ordinal))
            return;

        Name = name;
        Touch(modifiedById);
        OnNameChanged(name, modifiedById);
    }

    /// <summary>
    /// Called after the name changed, for the subclasses whose name leaves this service. It is a hook rather than an
    /// event here, because an event names the type of principal it happened to.
    /// </summary>
    protected virtual void OnNameChanged(string name, Guid? modifiedById)
    {
    }

    public void UpdateMetadata(string? description, Guid? modifiedById)
    {
        Description = description;
        Touch(modifiedById);
    }

    /// <summary>
    /// Adds a role and returns whether it was not already held. The subclass raises the event, because the event names
    /// the type of principal.
    /// </summary>
    protected bool TryAddRole(Role role)
    {
        if (_roles.Any(assigned => assigned.Id == role.Id)) return false;

        _roles.Add(role);
        return true;
    }

    /// <summary>Removes a role, returning it when it was held and null when it was not.</summary>
    protected Role? TryRemoveRole(Guid roleId)
    {
        var existing = _roles.FirstOrDefault(assigned => assigned.Id == roleId);
        if (existing is null) return null;

        _roles.Remove(existing);
        return existing;
    }

    /// <summary>
    /// Only writes the field. Subclasses expose the transitions they permit and raise their own events.
    /// </summary>
    protected void SetStatus(PrincipalStatus status) => Status = status;
}
