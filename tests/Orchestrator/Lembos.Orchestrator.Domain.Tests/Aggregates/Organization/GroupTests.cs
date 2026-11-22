using Lembos.Core.Organization;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Organization;

[TestClass]
public class GroupTests
{
    private static User CreateUser() => new("Jane Doe", "jane@example.com");

    // Why: a Group is an organizational unit — an unnamed group can't be
    // displayed or referenced meaningfully.
    [TestMethod]
    public void Constructor_WithEmptyName_Throws()
    {
        // Given
        var blankName = "  ";

        // When
        var construct = () => new Group(name: blankName);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: membership changes drive RBAC — downstream handlers (permission
    // caches, notifications) depend on this event to react to a user joining.
    [TestMethod]
    public void AddMember_RaisesGroupMemberAddedDomainEvent()
    {
        // Given
        var group = new Group("Platform Team");
        group.ClearDomainEvents();
        var user = CreateUser();

        // When
        group.AddMember(user, modifiedByUserId: null);

        // Then
        Assert.HasCount(1, group.Members);
        var raised = group.DomainEvents!.OfType<GroupMemberAddedDomainEvent>().Single();
        Assert.AreEqual(group.Id, raised.GroupId);
        Assert.AreEqual(user.Id, raised.MemberId);
    }

    // Why: re-adding an existing member must be idempotent — otherwise a
    // retried request would duplicate the member list and re-fire the event.
    [TestMethod]
    public void AddMember_WhenAlreadyMember_IsNoOpAndDoesNotRaiseEventAgain()
    {
        // Given
        var group = new Group("Platform Team");
        var user = CreateUser();
        group.AddMember(user, modifiedByUserId: null);
        group.ClearDomainEvents();

        // When
        group.AddMember(user, modifiedByUserId: null);

        // Then
        Assert.HasCount(1, group.Members);
        Assert.IsEmpty(group.DomainEvents!.OfType<GroupMemberAddedDomainEvent>());
    }

    // Why: membership removal must be observable the same way addition is —
    // RBAC caches need to invalidate the removed user's group-derived grants.
    [TestMethod]
    public void RemoveMember_RaisesGroupMemberRemovedDomainEvent()
    {
        // Given
        var group = new Group("Platform Team");
        var user = CreateUser();
        group.AddMember(user, modifiedByUserId: null);
        group.ClearDomainEvents();

        // When
        group.RemoveMember(user.Id, modifiedByUserId: null);

        // Then
        Assert.IsEmpty(group.Members);
        var raised = group.DomainEvents!.OfType<GroupMemberRemovedDomainEvent>().Single();
        Assert.AreEqual(group.Id, raised.GroupId);
        Assert.AreEqual(user.Id, raised.MemberId);
    }

    // Why: removing a non-member must be a safe no-op — a client retrying a
    // remove call (e.g. after a timeout) must not fail or emit a spurious event.
    [TestMethod]
    public void RemoveMember_WhenNotAMember_IsNoOpAndDoesNotRaiseEvent()
    {
        // Given
        var group = new Group("Platform Team");
        group.ClearDomainEvents();

        // When
        group.RemoveMember(Guid.NewGuid(), modifiedByUserId: null);

        // Then
        Assert.IsEmpty(group.DomainEvents!.OfType<GroupMemberRemovedDomainEvent>());
    }

    // Why: the parent-child edge has exactly one writer, ChangeParent, because that is
    // the only end at which the cycle check can be applied. A writable ChildGroups would
    // give the same relationship a second path with no cycle check and no event, so this
    // asserts the collection stays read-only — which is what keeps the check
    // unavoidable.
    [TestMethod]
    public void ChildGroups_IsReadOnly()
    {
        // Given
        var parent = new Group("Engineering");

        // Then — IReadOnlyCollection exposes no mutators, so the only path to the edge
        // is the child calling ChangeParent
        Assert.IsInstanceOfType<IReadOnlyCollection<Group>>(parent.ChildGroups);
        Assert.IsEmpty(parent.ChildGroups);
    }

    // Why: re-parenting a group must be observable (e.g. to recompute
    // inherited permissions down the new hierarchy branch).
    [TestMethod]
    public void ChangeParent_RaisesGroupParentChangedDomainEvent()
    {
        // Given
        var group = new Group("Platform Team");
        group.ClearDomainEvents();
        var newParentId = Guid.NewGuid();

        // When
        group.ChangeParent(newParentId, newParentAncestorIds: [newParentId], modifiedByUserId: null);

        // Then
        Assert.AreEqual(newParentId, group.ParentGroupId);
        var raised = group.DomainEvents!.OfType<GroupParentChangedDomainEvent>().Single();
        Assert.AreEqual(group.Id, raised.GroupId);
        Assert.AreEqual(newParentId, raised.NewParentGroupId);
    }

    // Why: reparenting must refuse a move that makes a group its own ancestor
    // (docs/domain/organization/behaviors.md, "Reparent a Group"). This covers a group made its own
    // parent (the chain holds only the group) and a deeper cycle (the group is further up a longer
    // chain). One check catches both: whether the group's id is in the new parent's ancestor chain.
    [TestMethod]
    public void ChangeParent_WhenNewParentAncestorChainContainsSelf_Throws()
    {
        // Given
        var group = new Group("Platform Team");
        var newParentId = Guid.NewGuid();
        var deeperAncestorId = Guid.NewGuid();

        // When
        var changeParent = () => group.ChangeParent(
            newParentId,
            newParentAncestorIds: [newParentId, deeperAncestorId, group.Id],
            modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(changeParent);
    }

    // Why: re-parenting into an unrelated branch of the hierarchy must
    // succeed — the cycle check must not be so broad it rejects legitimate
    // moves.
    [TestMethod]
    public void ChangeParent_WithNoCycle_Succeeds()
    {
        // Given
        var group = new Group("Platform Team");
        var newParentId = Guid.NewGuid();
        var unrelatedAncestorId = Guid.NewGuid();

        // When
        group.ChangeParent(newParentId, newParentAncestorIds: [newParentId, unrelatedAncestorId], modifiedByUserId: null);

        // Then
        Assert.AreEqual(newParentId, group.ParentGroupId);
    }

    // Why: the archive transition itself must actually take effect — every
    // other Archive test only covers the rejection path.
    [TestMethod]
    public void Archive_WhenValid_SetsStatusToArchived()
    {
        // Given
        var group = new Group("Platform Team");

        // When
        group.Archive(modifiedByUserId: null);

        // Then
        Assert.AreEqual(GroupStatus.Archived, group.Status);
    }

    // Why: archiving is a one-way-until-restored transition — archiving an
    // already-archived group would silently double-fire side effects if allowed.
    [TestMethod]
    public void Archive_WhenAlreadyArchived_Throws()
    {
        // Given
        var group = new Group("Platform Team");
        group.Archive(modifiedByUserId: null);

        // When
        var archiveAgain = () => group.Archive(modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(archiveAgain);
    }

    // Why: a Group is the owner of every entity in every other Module, and ownership is
    // the layer that decides who reaches those entities. Archiving a group therefore
    // changes who is accountable for real infrastructure and who can act on it — exactly
    // what the audit trail exists to record.
    [TestMethod]
    public void Archive_RaisesGroupArchivedDomainEventCarryingTheActor()
    {
        // Given
        var group = new Group("Platform Team");
        var admin = Guid.CreateVersion7();
        group.ClearDomainEvents();

        // When
        group.Archive(modifiedByUserId: admin);

        // Then
        var raised = group.DomainEvents!.OfType<GroupArchivedDomainEvent>().Single();
        Assert.AreEqual(group.Id, raised.GroupId);
        Assert.AreEqual(admin, raised.ArchivedById);
    }

    // Why: restoring only makes sense from the archived state — restoring an
    // already-active group would mask a caller's logic error.
    [TestMethod]
    public void Restore_WhenNotArchived_Throws()
    {
        // Given
        var group = new Group("Platform Team");

        // When
        var restore = () => group.Restore(modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(restore);
    }

    // Why: the restore transition must actually take effect. The other Restore tests
    // cover rejection paths, so this is the one that proves the accepted path does
    // something.
    [TestMethod]
    public void Restore_AfterArchive_SetsStatusToActive()
    {
        // Given
        var group = new Group("Platform Team");
        group.Archive(modifiedByUserId: null);

        // When
        group.Restore(modifiedByUserId: null);

        // Then
        Assert.AreEqual(GroupStatus.Active, group.Status);
    }

    // Why: restoring a group re-grants reach over everything it owns, so it is as
    // auditable as archiving it.
    [TestMethod]
    public void Restore_RaisesGroupRestoredDomainEventCarryingTheActor()
    {
        // Given
        var group = new Group("Platform Team");
        var admin = Guid.CreateVersion7();
        group.Archive(modifiedByUserId: admin);
        group.ClearDomainEvents();

        // When
        group.Restore(modifiedByUserId: admin);

        // Then
        var raised = group.DomainEvents!.OfType<GroupRestoredDomainEvent>().Single();
        Assert.AreEqual(group.Id, raised.GroupId);
        Assert.AreEqual(admin, raised.RestoredById);
    }

    // Why: a blank name is meaningless the same way an unnamed group is at
    // construction — UpdateName must enforce the same invariant.
    [TestMethod]
    public void UpdateName_WithEmptyName_Throws()
    {
        // Given
        var group = new Group("Platform Team");

        // When
        var updateName = () => group.UpdateName("  ", modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(updateName);
    }

    // Why: the happy path must actually change the field.
    [TestMethod]
    public void UpdateName_WithValidName_UpdatesName()
    {
        // Given
        var group = new Group("Platform Team");

        // When
        group.UpdateName("Core Platform Team", modifiedByUserId: null);

        // Then
        Assert.AreEqual("Core Platform Team", group.Name);
    }

    // Why: Description is optional free text with no format invariant — the
    // only thing worth locking in is that the value actually lands.
    [TestMethod]
    public void UpdateMetadata_UpdatesDescription()
    {
        // Given
        var group = new Group("Platform Team");

        // When
        group.UpdateMetadata("Owns the internal platform", modifiedByUserId: null);

        // Then
        Assert.AreEqual("Owns the internal platform", group.Description);
    }

    // Why: ReplaceTags is a full overwrite, not a merge, matching the
    // contract every other Replace* method in this domain has.
    [TestMethod]
    public void ReplaceTags_ReplacesExistingTags()
    {
        // Given
        var group = new Group("Platform Team", tags: ["old-tag"]);

        // When
        group.ReplaceTags(["new-tag"], modifiedByUserId: null);

        // Then
        Assert.AreSequenceEqual(["new-tag"], group.Tags.ToList(), SequenceOrder.InAnyOrder);
    }

    // Why: same full-overwrite contract as ReplaceTags, for Links.
    [TestMethod]
    public void ReplaceLinks_ReplacesExistingLinks()
    {
        // Given
        var group = new Group("Platform Team");
        var link = new EntityLink("https://example.com", null, null, null);

        // When
        group.ReplaceLinks([link], modifiedByUserId: null);

        // Then
        Assert.HasCount(1, group.Links);
        Assert.AreEqual(link, group.Links.Single());
    }
}
