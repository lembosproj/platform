using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;

public record GroupCreatedDomainEvent(
    Guid GroupId,
    string Name) : IDomainEvent
{
    public Guid EntityId => GroupId;
    public string EntityType => OrganizationEntityTypes.Group;
    public string EventName => "group-created";

    public string Describe() => $"Created as {Name}";
}

/// <summary>
/// Carries the old parent as well as the new one, because a move changes who reaches what the group owns (ADR006).
/// </summary>
public record GroupParentChangedDomainEvent(
    Guid GroupId,
    Guid? OldParentGroupId,
    Guid? NewParentGroupId) : IDomainEvent
{
    public Guid EntityId => GroupId;
    public string EntityType => OrganizationEntityTypes.Group;
    public string EventName => "group-parent-changed";

    public string Describe() => (OldParentGroupId, NewParentGroupId) switch
    {
        (null, not null) => "Placed under another group",
        (not null, null) => "Made a top-level group",
        _ => "Moved under another group"
    };
}

// Group membership decides ownership reach, and reach is answered from claims. Adding or removing a member
// therefore has to reach Identity, which is a workflow rather than an inline call.
public record GroupMemberAddedDomainEvent(
    Guid GroupId,
    Guid MemberId) : IDomainEvent
{
    public Guid EntityId => GroupId;
    public string EntityType => OrganizationEntityTypes.Group;
    public string EventName => "group-member-added";

    public string Describe() => "A member was added";
}

public record GroupMemberRemovedDomainEvent(
    Guid GroupId,
    Guid MemberId) : IDomainEvent
{
    public Guid EntityId => GroupId;
    public string EntityType => OrganizationEntityTypes.Group;
    public string EventName => "group-member-removed";

    public string Describe() => "A member was removed";
}

// ── Status transitions ──
// A Group is the owner of every entity in every other Module, so archiving one changes
// who is accountable for real infrastructure and who reaches it. That is exactly the
// type of thing the audit trail exists to record.

public record GroupArchivedDomainEvent(
    Guid GroupId,
    Guid? ArchivedById) : IDomainEvent
{
    public Guid EntityId => GroupId;
    public string EntityType => OrganizationEntityTypes.Group;
    public string EventName => "group-archived";

    public string Describe() => "Archived";
}

public record GroupRestoredDomainEvent(
    Guid GroupId,
    Guid? RestoredById) : IDomainEvent
{
    public Guid EntityId => GroupId;
    public string EntityType => OrganizationEntityTypes.Group;
    public string EventName => "group-restored";

    public string Describe() => "Restored from the archive";
}

public record GroupRenamedDomainEvent(
    Guid GroupId,
    string OldName,
    string NewName) : IDomainEvent
{
    public Guid EntityId => GroupId;
    public string EntityType => OrganizationEntityTypes.Group;
    public string EventName => "group-renamed";

    public string Describe() => Renamed(OldName, NewName);
}

/// <summary>
/// The description, tags or links changed. These are what a group's page and card say about it, not what it is.
/// </summary>
public record GroupDetailsChangedDomainEvent(
    Guid GroupId,
    string Name) : IDomainEvent
{
    public Guid EntityId => GroupId;
    public string EntityType => OrganizationEntityTypes.Group;
    public string EventName => "group-details-changed";

    public string Describe() => "Description, tags or links changed";
}
