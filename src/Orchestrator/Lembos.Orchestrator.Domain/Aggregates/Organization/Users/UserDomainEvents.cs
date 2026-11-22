using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Users;

public record UserCreatedDomainEvent(
    Guid UserId,
    string Email) : IDomainEvent
{
    public Guid EntityId => UserId;
    public string EntityType => OrganizationEntityTypes.User;
    public string EventName => "user-created";

    public string Describe() => $"Created for {Email}";
}

// A role assignment changes what the principal may do, which lives in Identity's claims rather than here.
public record UserRoleAssignedDomainEvent(
    Guid UserId,
    Guid RoleId,
    string RoleName) : IDomainEvent
{
    public Guid EntityId => UserId;
    public string EntityType => OrganizationEntityTypes.User;
    public string EventName => "user-role-assigned";

    public string Describe() => $"Given the {RoleName} role";
}

public record UserRoleRemovedDomainEvent(
    Guid UserId,
    Guid RoleId,
    string RoleName) : IDomainEvent
{
    public Guid EntityId => UserId;
    public string EntityType => OrganizationEntityTypes.User;
    public string EventName => "user-role-removed";

    public string Describe() => $"The {RoleName} role taken away";
}

// ── Profile ──
//
// A person's name and address are claims Identity issues, so changing either here leaves it
// issuing the old one until it is told.
//
// One event per field rather than one carrying both. A single "profile changed" event looks
// tidier and is a lie whenever a command changes only one of them: it would have to carry the
// other field's current value too, and an audit entry that names a value nothing just changed
// reads as a change that never happened. Two events that each state one fact cost nothing —
// what they oblige is the same convergent sync, and two triggers for one aggregate in one
// commit are collapsed where they are written.
//
// Neither is raised when the value is already what is being asked for. A directory sync
// re-asserts every field it owns on every pass, so without that guard each pass would put a
// trigger on the table for every person it knows about, for ever.

public record UserNameChangedDomainEvent(
    Guid UserId,
    string Name,
    Guid? ChangedById) : IDomainEvent
{
    public Guid EntityId => UserId;
    public string EntityType => OrganizationEntityTypes.User;
    public string EventName => "user-name-changed";

    public string Describe() => $"Name changed to {Name}";
}

public record UserEmailChangedDomainEvent(
    Guid UserId,
    string Email,
    Guid? ChangedById) : IDomainEvent
{
    public Guid EntityId => UserId;
    public string EntityType => OrganizationEntityTypes.User;
    public string EventName => "user-email-changed";

    public string Describe() => $"Email address changed to {Email}";
}

// ── Status transitions ──
//
// Every transition raises an event because the audit trail is built from nothing else,
// and "this account was archived, by whom, and when" has to be answerable from it.
// Under GDPR-scope auditing that is a requirement rather than a nicety, and archiving
// is the act that revokes someone's access.
//
// These also start the Identity-side work. Locking the account, revoking tokens and
// updating the security slot are a cross-service effect, so the event is mapped to a
// durable workflow trigger written in the same transaction as the transition (ADR007).
// The mapping is a pure function and not a handler (ADR008), so an event has exactly one
// consequence beyond its audit entry and no sync has a second, competing trigger.

/// <summary>Somebody asked for an invited person's invitation to be sent again.</summary>
/// <remarks>
/// Mapped to provisioning, which finds the account already there, re-reads the person and sends a link minted then —
/// so a person who accepted or was archived meanwhile is sent nothing.
/// </remarks>
public record UserInvitationResentDomainEvent(
    Guid UserId,
    Guid? RequestedById) : IDomainEvent
{
    public Guid EntityId => UserId;
    public string EntityType => OrganizationEntityTypes.User;
    public string EventName => "user-invitation-resent";

    public string Describe() => "Invitation sent again";
}

public record UserActivatedDomainEvent(
    Guid UserId,
    Guid? ActivatedById) : IDomainEvent
{
    public Guid EntityId => UserId;
    public string EntityType => OrganizationEntityTypes.User;
    public string EventName => "user-activated";

    public string Describe() => "Activated, and able to sign in";
}

public record UserArchivedDomainEvent(
    Guid UserId,
    Guid? ArchivedById) : IDomainEvent
{
    public Guid EntityId => UserId;
    public string EntityType => OrganizationEntityTypes.User;
    public string EventName => "user-archived";

    public string Describe() => "Archived, and no longer able to sign in";
}

public record UserRestoredDomainEvent(
    Guid UserId,
    Guid? RestoredById) : IDomainEvent
{
    public Guid EntityId => UserId;
    public string EntityType => OrganizationEntityTypes.User;
    public string EventName => "user-restored";

    public string Describe() => "Restored from the archive";
}

/// <summary>Identity took the person's latest access change, so the tokens it issues now carry it.</summary>
/// <remarks>
/// Mapped to no workflow: it is the sync's own report, and a sync started from it would confirm itself forever.
/// Announced like any change, which is what tells the person's open Portal to renew their token.
/// </remarks>
public record UserAccessSyncedDomainEvent(Guid UserId, long ConcurrencyToken) : IDomainEvent
{
    public Guid EntityId => UserId;
    public string EntityType => OrganizationEntityTypes.User;
    public string EventName => "user-access-synced";

    public string Describe() => "Access changes reached sign-in";
}
