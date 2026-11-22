using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Roles;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Users;

/// <summary>
/// A person who uses the platform. Linked to Groups for reach (ADR006), and to an external identity provider for
/// sign-in.
/// </summary>
public class User : Principal, IAggregateRoot
{
    // Collections
    private readonly List<string> _tags = [];
    public IReadOnlyCollection<string> Tags => _tags.AsReadOnly();

    private readonly List<EntityLink> _links = [];
    public IReadOnlyCollection<EntityLink> Links => _links.AsReadOnly();

    // Platform Profile (user-specific)
    public string Email { get; private set; } = null!;

    // Group membership (direct M2M skip navigation to Groups)
    private readonly List<Group> _groups = [];
    public virtual IReadOnlyCollection<Group> Groups => _groups.AsReadOnly();

    /// <summary>
    /// The concurrency token at which this person's access last changed, until the Identity sync confirms that
    /// Identity has taken it. Null when nothing is owed.
    /// </summary>
    public long? PendingAccessConcurrencyToken { get; private set; }

    /// <summary>Whether a change to what this person may do has not yet reached the tokens Identity issues.</summary>
    public bool AwaitsIdentitySync => PendingAccessConcurrencyToken is not null;

    // EF Core
    protected User() { }

    public User(
        string name,
        string email,
        string? description = null,
        IEnumerable<string>? tags = null,
        IEnumerable<EntityLink>? links = null,
        Guid? createdById = null,
        Guid? id = null)
        : base(name, description, createdById, id)
    {
        if (string.IsNullOrWhiteSpace(email))
            throw new OrchestratorDomainException("Email is required.");

        Email = email;
        Status = PrincipalStatus.Invited;

        if (tags is not null) _tags.AddRange(tags);
        if (links is not null) _links.AddRange(links);

        RaiseDomainEvent(new UserCreatedDomainEvent(Id, email));
    }

    /// <summary>Creates an active user with a fixed id, for seeding.</summary>
    /// <remarks>
    /// The creation event is kept, so the audit trail says when the person started to exist. The event also writes a
    /// provisioning trigger, so this is only for the bootstrap administrator: <c>WorkflowTriggerMap</c> excludes it by
    /// id, because Identity seeds that account itself. Sample users are built through the constructor and invited.
    /// </remarks>
    public static User CreateSeeded(
        Guid id,
        string name,
        string email,
        Guid? createdById = null)
    {
        var user = new User(name, email, createdById: createdById, id: id);
        user.SetStatus(PrincipalStatus.Active);
        return user;
    }

    /// <summary>
    /// Creates a user who registered through an allow-listed external identity provider. The user starts Active and
    /// skips the Invited step. No role is assigned: the Application layer finds the default role and assigns it.
    /// </summary>
    /// <param name="id">
    /// The id the account already has in Identity, so a token's <c>sub</c> resolves here. The constructor takes it,
    /// because <c>UserCreatedDomainEvent</c> is raised during construction and would otherwise carry another id.
    /// </param>
    /// <param name="createdById">
    /// The platform principal. A person cannot be their own creator before they exist.
    /// </param>
    public static User CreateSelfRegistered(
        Guid id,
        string name,
        string email,
        Guid createdById,
        string? description = null,
        IEnumerable<string>? tags = null,
        IEnumerable<EntityLink>? links = null)
    {
        var user = new User(name, email, description, tags, links, createdById, id);
        user.Status = PrincipalStatus.Active;
        return user;
    }

    // ── Mutations ──

    public void ChangeEmail(string email, Guid? modifiedById)
    {
        if (string.IsNullOrWhiteSpace(email))
            throw new OrchestratorDomainException("Email is required.");

        // Case-insensitively, because an address that differs only in case is the same address — and
        // re-asserting it would put a sync on the trigger table that has nothing to carry.
        if (string.Equals(Email, email, StringComparison.OrdinalIgnoreCase))
            return;

        Email = email;
        Touch(modifiedById);
        RaiseDomainEvent(new UserEmailChangedDomainEvent(Id, email, modifiedById));
    }

    /// <summary>
    /// A person's name is a claim Identity issues, so changing it here obliges a sync.
    /// </summary>
    protected override void OnNameChanged(string name, Guid? modifiedById) =>
        RaiseDomainEvent(new UserNameChangedDomainEvent(Id, name, modifiedById));

    public void ReplaceTags(IEnumerable<string> tags, Guid? modifiedById)
    {
        _tags.Clear();
        _tags.AddRange(tags);
        Touch(modifiedById);
    }

    public void ReplaceLinks(IEnumerable<EntityLink> links, Guid? modifiedById)
    {
        _links.Clear();
        _links.AddRange(links);
        Touch(modifiedById);
    }

    public void Archive(Guid? modifiedById)
    {
        if (modifiedById == Id)
            throw new OrchestratorDomainException("A user cannot archive themselves.");
        if (Status == PrincipalStatus.Archived)
            throw new OrchestratorDomainException($"User '{Id}' is already archived.");

        SetStatus(PrincipalStatus.Archived);
        Touch(modifiedById);
        AccessChanged();
        RaiseDomainEvent(new UserArchivedDomainEvent(Id, modifiedById));
    }

    public void Restore(Guid? modifiedById)
    {
        if (modifiedById == Id)
            throw new OrchestratorDomainException("A user cannot restore themselves.");
        if (Status != PrincipalStatus.Archived)
            throw new OrchestratorDomainException($"User '{Id}' is not archived.");

        SetStatus(PrincipalStatus.Active);
        Touch(modifiedById);
        AccessChanged();
        RaiseDomainEvent(new UserRestoredDomainEvent(Id, modifiedById));
    }

    /// <summary>Asks for the person's invitation to be sent again, with a link minted now.</summary>
    /// <remarks>
    /// For a link that was lost, or is a day old and no longer accepted. Only an invited person has one to send.
    /// </remarks>
    public void ResendInvitation(Guid? requestedById)
    {
        if (Status != PrincipalStatus.Invited)
        {
            throw new OrchestratorDomainException(Status == PrincipalStatus.Archived
                ? $"{Name} is archived and is owed no invitation."
                : $"{Name} has already accepted their invitation.");
        }

        Touch(requestedById);
        RaiseDomainEvent(new UserInvitationResentDomainEvent(Id, requestedById));
    }

    public void Activate(Guid? modifiedById)
    {
        if (Status != PrincipalStatus.Invited)
            throw new OrchestratorDomainException($"User '{Id}' is not in invited state.");

        // Not an access change Identity is owed: activation is Identity's own report of a first sign-in, so the
        // account it would be carried to is the one it came from.
        SetStatus(PrincipalStatus.Active);
        Touch(modifiedById);
        RaiseDomainEvent(new UserActivatedDomainEvent(Id, modifiedById));
    }

    // ── Role assignments ──

    /// <remarks>
    /// Refuses a role that grants a permission only a machine may hold. The check comes before the no-op return, so
    /// assigning such a role again to a person who already holds it is still refused.
    /// </remarks>
    public void AssignRole(Role role, Guid? assignedById)
    {
        if (role.IsMachineOnly)
            throw new OrchestratorDomainException(
                $"Role '{role.Name}' grants {string.Join(", ", role.InternalPermissions)}, which only a service "
                + "account may hold. A person cannot be given it.");

        if (!TryAddRole(role)) return;

        Touch(assignedById);
        AccessChanged();
        RaiseDomainEvent(new UserRoleAssignedDomainEvent(Id, role.Id, role.Name));
    }

    public void RemoveRole(Guid roleId, Guid? modifiedById)
    {
        if (TryRemoveRole(roleId) is not { } removed) return;

        Touch(modifiedById);
        AccessChanged();
        RaiseDomainEvent(new UserRoleRemovedDomainEvent(Id, roleId, removed.Name));
    }

    // ── Identity sync ──

    /// <summary>
    /// The sync reports that Identity took this person as they were at <paramref name="concurrencyToken"/>.
    /// </summary>
    /// <remarks>
    /// A sync that read the person before the change carried the old access, so it does not end the wait. A
    /// redelivered confirmation finds nothing owed. It touches like any change, so the token moves and an open page
    /// reads again (ADR013). The event is the one audit entry that says when the change took effect.
    /// </remarks>
    public void ConfirmIdentitySynced(long concurrencyToken, Guid? confirmedById)
    {
        if (PendingAccessConcurrencyToken is not { } pending || concurrencyToken < pending)
            return;

        PendingAccessConcurrencyToken = null;
        Touch(confirmedById);
        RaiseDomainEvent(new UserAccessSyncedDomainEvent(Id, concurrencyToken));
    }

    /// <summary>Records that what this person may do changed at the concurrency token just touched.</summary>
    /// <remarks>
    /// Not for the principals seeded on both sides. No sync runs for them (see <see cref="SeededPrincipals"/>), so a
    /// wait recorded here would never clear.
    /// </remarks>
    private void AccessChanged()
    {
        if (!SeededPrincipals.Contains(Id))
            PendingAccessConcurrencyToken = ConcurrencyToken;
    }
}
