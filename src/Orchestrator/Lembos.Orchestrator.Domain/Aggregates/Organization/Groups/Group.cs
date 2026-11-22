using Lembos.Core.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;

/// <summary>An organizational unit. A group has an optional parent group, and its members are users.</summary>
public class Group : AuditableEntity<Principal>, IAggregateRoot, IArchivable
{
    // Identity
    public string Name { get; private set; } = null!;

    // Metadata
    public string? Description { get; private set; }
    public GroupStatus Status { get; private set; }

    /// <inheritdoc />
    public bool IsArchived => Status == GroupStatus.Archived;

    // Collections
    private readonly List<string> _tags = [];
    public IReadOnlyCollection<string> Tags => _tags.AsReadOnly();

    private readonly List<EntityLink> _links = [];
    public IReadOnlyCollection<EntityLink> Links => _links.AsReadOnly();

    // Group hierarchy
    public Guid? ParentGroupId { get; private set; }
    public virtual Group? ParentGroup { get; private set; }

    // Members (direct M2M skip navigation to Users)
    private readonly List<User> _members = [];
    public virtual IReadOnlyCollection<User> Members => _members.AsReadOnly();

    // Read-only: the parent-child edge is written from the child's side, via
    // ChangeParent, which is the only place the cycle check can be applied.
    private readonly List<Group> _childGroups = [];
    public virtual IReadOnlyCollection<Group> ChildGroups => _childGroups.AsReadOnly();

    // EF Core
    protected Group() { }

    public Group(
        string name,
        string? description = null,
        Guid? parentGroupId = null,
        IEnumerable<string>? tags = null,
        IEnumerable<EntityLink>? links = null,
        Guid? createdById = null)
        : base(createdById)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new OrchestratorDomainException("Name is required.");

        Name = name;
        Description = description;
        ParentGroupId = parentGroupId;
        Status = GroupStatus.Active;

        if (tags is not null) _tags.AddRange(tags);
        if (links is not null) _links.AddRange(links);

        RaiseDomainEvent(new GroupCreatedDomainEvent(Id, Name));
    }

    /// <summary>Creates a group with a fixed id, for seeding.</summary>
    public static Group CreateSeeded(
        Guid id,
        string name,
        string? description = null,
        Guid? createdById = null)
    {
        return new Group
        {
            Id = id,
            Name = name,
            Description = description,
            Status = GroupStatus.Active,
            CreatedAt = DateTimeOffset.UtcNow,
            CreatedById = createdById,
            ConcurrencyToken = 1
        };
    }

    // ── Mutations ──

    public void UpdateName(string name, Guid? modifiedByUserId)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new OrchestratorDomainException("Name is required.");

        var oldName = Name;
        Name = name;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new GroupRenamedDomainEvent(Id, oldName, name));
    }

    public void UpdateMetadata(string? description, Guid? modifiedByUserId)
    {
        Description = description;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new GroupDetailsChangedDomainEvent(Id, Name));
    }

    public void ReplaceTags(IEnumerable<string> tags, Guid? modifiedByUserId)
    {
        _tags.Clear();
        _tags.AddRange(tags);
        Touch(modifiedByUserId);
        RaiseDomainEvent(new GroupDetailsChangedDomainEvent(Id, Name));
    }

    public void ReplaceLinks(IEnumerable<EntityLink> links, Guid? modifiedByUserId)
    {
        _links.Clear();
        _links.AddRange(links);
        Touch(modifiedByUserId);
        RaiseDomainEvent(new GroupDetailsChangedDomainEvent(Id, Name));
    }

    public void Archive(Guid? modifiedByUserId)
    {
        if (Status == GroupStatus.Archived)
            throw new OrchestratorDomainException($"Group '{Id}' is already archived.");

        Status = GroupStatus.Archived;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new GroupArchivedDomainEvent(Id, modifiedByUserId));
    }

    public void Restore(Guid? modifiedByUserId)
    {
        if (Status != GroupStatus.Archived)
            throw new OrchestratorDomainException($"Group '{Id}' is not archived.");

        Status = GroupStatus.Active;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new GroupRestoredDomainEvent(Id, modifiedByUserId));
    }

    /// <summary>
    /// <paramref name="newParentAncestorIds"/> is the full ancestor chain of <paramref name="parentGroupId"/>,
    /// including itself. The caller reads it, because one instance cannot see the rest of the hierarchy.
    /// </summary>
    public void ChangeParent(Guid? parentGroupId, IReadOnlyCollection<Guid> newParentAncestorIds, Guid? modifiedByUserId)
    {
        if (parentGroupId is not null && newParentAncestorIds.Contains(Id))
            throw new OrchestratorDomainException(
                $"Cannot set parent group '{parentGroupId}': would create a cyclic group hierarchy.");

        if (ParentGroupId == parentGroupId)
            return;

        var oldParentGroupId = ParentGroupId;
        ParentGroupId = parentGroupId;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new GroupParentChangedDomainEvent(Id, oldParentGroupId, parentGroupId));
    }

    public void AddMember(User user, Guid? modifiedByUserId)
    {
        if (_members.Any(m => m.Id == user.Id)) return;

        _members.Add(user);
        Touch(modifiedByUserId);
        RaiseDomainEvent(new GroupMemberAddedDomainEvent(Id, user.Id));
    }

    public void RemoveMember(Guid userId, Guid? modifiedByUserId)
    {
        var existing = _members.FirstOrDefault(m => m.Id == userId);
        if (existing is null) return;

        _members.Remove(existing);
        Touch(modifiedByUserId);
        RaiseDomainEvent(new GroupMemberRemovedDomainEvent(Id, userId));
    }

    // There is deliberately no AddChildGroup / RemoveChildGroup. The parent-child edge
    // has one writer, ChangeParent, because that is the only end at which the cycle
    // check can be applied — a group can see its own intended ancestor chain, a parent
    // cannot see whether the child it is adopting is already above it. Two writers
    // would mean the same relationship could be created with two different sets of
    // guarantees. ChildGroups above is the read side of that one edge.
}
