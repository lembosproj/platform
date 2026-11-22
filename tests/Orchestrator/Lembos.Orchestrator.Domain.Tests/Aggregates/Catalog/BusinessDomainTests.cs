using Lembos.Core.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.BusinessDomains;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Catalog;

/// <summary>
/// BusinessDomain groups software systems and can nest under a broader business domain. Two families
/// of test carry the most weight. The reparenting tests, because a cyclic domain tree is not a
/// validation nicety — any traversal of it, whether rendering the catalog or resolving inherited
/// ownership, would fail to terminate. And the ladder tests, because <c>Type</c> is what makes the
/// tree's depth mean something: without them a Capability could parent a BusinessArea and "how broad
/// is this domain" would stop being answerable from its type.
/// </summary>
[TestClass]
public class BusinessDomainTests
{
    private static QualifiedName Name(string name = "payments") =>
        QualifiedName.In("default", name);

    private static BusinessDomain CreateDomain(
        Guid? ownerId = null,
        BusinessDomainType type = BusinessDomainType.Capability,
        Guid? parentBusinessDomainId = null,
        BusinessDomainType? parentType = null,
        CatalogMetadata? metadata = null) =>
        new(
            name: Name(),
            ownerId: ownerId ?? Guid.CreateVersion7(),
            type: type,
            parentBusinessDomainId: parentBusinessDomainId,
            // A supplied parent needs a type or construction is rejected, so default to the one
            // level that can legally parent a Capability.
            parentType: parentType ?? (parentBusinessDomainId is null ? null : BusinessDomainType.BusinessArea),
            metadata: metadata,
            createdById: null);

    // ── Construction ──

    [TestMethod]
    public void Constructor_WithValidArguments_SetsDefaultsAndRaisesCreatedEventWithPayload()
    {
        // Given
        var ownerId = Guid.CreateVersion7();

        // When
        var domain = CreateDomain(ownerId);

        // Then
        Assert.AreEqual("default/payments", domain.Name.ToString());
        Assert.AreEqual(ownerId, domain.OwnerId);
        Assert.AreEqual(BusinessDomainType.Capability, domain.Type);
        Assert.AreEqual(BusinessDomainStatus.Active, domain.Status);
        Assert.AreEqual(1, domain.ConcurrencyToken);

        var raised = domain.DomainEvents!.OfType<BusinessDomainCreatedDomainEvent>().Single();
        Assert.AreEqual("default/payments", raised.Name);
        Assert.AreEqual("Capability", raised.Type);
    }

    [TestMethod]
    public void ToRef_ProducesDomainTypeReference()
    {
        // Given
        var domain = CreateDomain();

        // When / Then
        Assert.AreEqual("business-domain", domain.ToRef().Type);
        Assert.AreEqual(domain.Id, domain.ToRef().Id);
    }

    [TestMethod]
    public void Constructor_WithNullName_Throws()
    {
        // Given / When
        var construct = () => new BusinessDomain(
            name: null!, ownerId: Guid.CreateVersion7(), type: BusinessDomainType.Capability,
            parentBusinessDomainId: null, parentType: null, metadata: null, createdById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void Constructor_WithEmptyOwner_Throws()
    {
        // Given / When
        var construct = () => CreateDomain(ownerId: Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // ── ChangeParent (cycle check) ──

    // Why: a cyclic domain tree is not a validation nicety — any traversal of it, whether rendering
    // the catalog or resolving inherited ownership, would fail to terminate.
    [TestMethod]
    public void ChangeParentDomain_WhenNewParentIsADescendant_Throws()
    {
        // Given
        var domain = CreateDomain();
        var wouldBeParent = Guid.CreateVersion7();

        // When — the intended parent's ancestor chain contains this domain, so the
        // parent is one of its own descendants
        var reparent = () => domain.ChangeParent(
            wouldBeParent, BusinessDomainType.BusinessArea, [wouldBeParent, domain.Id], Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(reparent);
    }

    [TestMethod]
    public void ChangeParentDomain_ToUnrelatedParent_RaisesEventWithOldAndNew()
    {
        // Given
        var domain = CreateDomain();
        var newParentId = Guid.CreateVersion7();
        domain.ClearDomainEvents();

        // When
        domain.ChangeParent(newParentId, BusinessDomainType.BusinessArea, [newParentId], Guid.CreateVersion7());

        // Then
        Assert.AreEqual(newParentId, domain.ParentBusinessDomainId);
        var raised = domain.DomainEvents!.OfType<BusinessDomainParentChangedDomainEvent>().Single();
        Assert.IsNull(raised.OldParentBusinessDomainId);
        Assert.AreEqual(newParentId, raised.NewParentBusinessDomainId);
    }

    // Why: detaching passes null, and the cycle check must not fire for it — there is
    // no parent to form a cycle with. Making the check unconditional would make
    // top-level domains unreachable.
    [TestMethod]
    public void ChangeParentDomain_ToNull_Detaches()
    {
        // Given
        var parentId = Guid.CreateVersion7();
        var domain = CreateDomain(parentBusinessDomainId: parentId);
        domain.ClearDomainEvents();

        // When
        domain.ChangeParent(null, null, [], Guid.CreateVersion7());

        // Then
        Assert.IsNull(domain.ParentBusinessDomainId);
        var raised = domain.DomainEvents!.OfType<BusinessDomainParentChangedDomainEvent>().Single();
        Assert.AreEqual(parentId, raised.OldParentBusinessDomainId);
        Assert.IsNull(raised.NewParentBusinessDomainId);
    }

    [TestMethod]
    public void ChangeParentDomain_ToSameValue_IsNoOp()
    {
        // Given
        var parentId = Guid.CreateVersion7();
        var domain = CreateDomain(parentBusinessDomainId: parentId);
        domain.ClearDomainEvents();

        // When
        domain.ChangeParent(parentId, BusinessDomainType.BusinessArea, [parentId], Guid.CreateVersion7());

        // Then
        Assert.IsEmpty(domain.DomainEvents ?? []);
    }

    [TestMethod]
    public void ChangeParentDomain_WithEmptyActor_Throws()
    {
        // Given
        var domain = CreateDomain();

        // When
        var reparent = () => domain.ChangeParent(
            Guid.CreateVersion7(), BusinessDomainType.BusinessArea, [], Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(reparent);
    }

    // ── ChangeType ──

    [TestMethod]
    public void ChangeType_ToDifferentValue_RaisesEventWithOldAndNew()
    {
        // Given
        var domain = CreateDomain(type: BusinessDomainType.BusinessArea);
        domain.ClearDomainEvents();

        // When
        domain.ChangeType(BusinessDomainType.Capability, parentType: null, hasChildDomains: false, Guid.CreateVersion7());

        // Then
        var raised = domain.DomainEvents!.OfType<BusinessDomainTypeChangedDomainEvent>().Single();
        Assert.AreEqual("BusinessArea", raised.OldType);
        Assert.AreEqual("Capability", raised.NewType);
    }

    [TestMethod]
    public void ChangeType_ToSameValue_IsNoOp()
    {
        // Given
        var domain = CreateDomain(type: BusinessDomainType.BusinessArea);
        domain.ClearDomainEvents();

        // When
        domain.ChangeType(BusinessDomainType.BusinessArea, parentType: null, hasChildDomains: false, Guid.CreateVersion7());

        // Then
        Assert.IsEmpty(domain.DomainEvents ?? []);
    }

    [TestMethod]
    public void ChangeType_WhenUndefined_Throws()
    {
        // Given
        var domain = CreateDomain();

        // When
        var change = () => domain.ChangeType(
            (BusinessDomainType)99, parentType: null, hasChildDomains: false, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    // Why: the child's own type is only half the rule. Demoting a populated BusinessArea to a leaf
    // breaks the invariant at the children, none of which this aggregate can see — so the caller has
    // to report whether any exist, and the aggregate has to refuse when they do.
    [TestMethod]
    public void ChangeType_DemotingAPopulatedAreaToALeaf_Throws()
    {
        // Given
        var domain = CreateDomain(type: BusinessDomainType.BusinessArea);

        // When
        var change = () => domain.ChangeType(
            BusinessDomainType.Capability, parentType: null, hasChildDomains: true, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    [TestMethod]
    public void ChangeType_DemotingAnEmptyAreaToALeaf_IsAllowed()
    {
        // Given
        var domain = CreateDomain(type: BusinessDomainType.BusinessArea);

        // When
        domain.ChangeType(
            BusinessDomainType.Capability, parentType: null, hasChildDomains: false, Guid.CreateVersion7());

        // Then
        Assert.AreEqual(BusinessDomainType.Capability, domain.Type);
    }

    [TestMethod]
    public void ChangeType_ToATypeItsExistingParentCannotHold_Throws()
    {
        // Given — a Capability under a BusinessArea
        var parentId = Guid.CreateVersion7();
        var domain = CreateDomain(type: BusinessDomainType.Capability, parentBusinessDomainId: parentId);

        // When — promoting it to a peer of its own parent
        var change = () => domain.ChangeType(
            BusinessDomainType.BusinessArea,
            parentType: BusinessDomainType.BusinessArea,
            hasChildDomains: false,
            Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    // ── The ladder ──

    [TestMethod]
    public void Constructor_NestingACapabilityUnderABusinessArea_IsAllowed()
    {
        // Given / When
        var domain = CreateDomain(
            type: BusinessDomainType.Capability,
            parentBusinessDomainId: Guid.CreateVersion7(),
            parentType: BusinessDomainType.BusinessArea);

        // Then
        Assert.AreEqual(BusinessDomainType.Capability, domain.Type);
    }

    // Why: Capability is the leaf of the ladder. Allowing it to parent anything would make depth
    // meaningless — a domain's type would stop telling you how broad it is.
    [TestMethod]
    public void Constructor_NestingUnderACapability_Throws()
    {
        // Given / When
        var construct = () => CreateDomain(
            type: BusinessDomainType.Capability,
            parentBusinessDomainId: Guid.CreateVersion7(),
            parentType: BusinessDomainType.Capability);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: peers are rejected as well as inversions. Two business areas nested one inside the other
    // would express containment the type system already claims to express.
    [TestMethod]
    public void Constructor_NestingABusinessAreaUnderABusinessArea_Throws()
    {
        // Given / When
        var construct = () => CreateDomain(
            type: BusinessDomainType.BusinessArea,
            parentBusinessDomainId: Guid.CreateVersion7(),
            parentType: BusinessDomainType.BusinessArea);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: a parent id with no parent type cannot be checked at all. Silently accepting it would let
    // every ladder rule be bypassed by omitting an argument.
    [TestMethod]
    public void Constructor_WithParentIdButNoParentType_Throws()
    {
        // Given / When
        var construct = () => new BusinessDomain(
            name: Name(),
            ownerId: Guid.CreateVersion7(),
            type: BusinessDomainType.Capability,
            parentBusinessDomainId: Guid.CreateVersion7(),
            parentType: null,
            metadata: null,
            createdById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void ChangeParent_MovingACapabilityUnderACapability_Throws()
    {
        // Given
        var domain = CreateDomain(type: BusinessDomainType.Capability);
        var newParentId = Guid.CreateVersion7();

        // When
        var reparent = () => domain.ChangeParent(
            newParentId, BusinessDomainType.Capability, [newParentId], Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(reparent);
    }

    [TestMethod]
    public void CanParent_IsTrueForBusinessAreaAndFalseForCapability()
    {
        Assert.IsTrue(BusinessDomain.CanParent(BusinessDomainType.BusinessArea));
        Assert.IsFalse(BusinessDomain.CanParent(BusinessDomainType.Capability));
    }

    // ── Rename ──

    [TestMethod]
    public void Rename_ToDifferentName_RaisesRenamedEvent()
    {
        // Given
        var domain = CreateDomain();
        domain.ClearDomainEvents();

        // When
        domain.Rename(QualifiedName.In("default", "payments-and-risk"), Guid.CreateVersion7());

        // Then
        var raised = domain.DomainEvents!.OfType<CatalogEntityRenamedDomainEvent>().Single();
        Assert.AreEqual("default/payments", raised.OldName);
        Assert.AreEqual("default/payments-and-risk", raised.NewName);
        Assert.AreEqual("business-domain", raised.EntityType);
    }

    // ── Archive / Restore / ChangeOwner ──

    [TestMethod]
    public void Archive_RaisesCatalogEntityArchivedDomainEvent_WithBusinessDomainEntityType()
    {
        // Given
        var domain = CreateDomain();
        domain.ClearDomainEvents();

        // When
        domain.Archive(Guid.CreateVersion7());

        // Then
        Assert.AreEqual(BusinessDomainStatus.Archived, domain.Status);
        var raised = domain.DomainEvents!.OfType<CatalogEntityArchivedDomainEvent>().Single();
        Assert.AreEqual("business-domain", raised.EntityType);
    }

    [TestMethod]
    public void Archive_WhenAlreadyArchived_Throws()
    {
        // Given
        var domain = CreateDomain();
        domain.Archive(Guid.CreateVersion7());

        // When
        var archiveAgain = () => domain.Archive(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(archiveAgain);
    }

    [TestMethod]
    public void Restore_RaisesCatalogEntityRestoredDomainEvent_WithBusinessDomainEntityType()
    {
        // Given
        var domain = CreateDomain();
        domain.Archive(Guid.CreateVersion7());
        domain.ClearDomainEvents();

        // When
        domain.Restore(Guid.CreateVersion7());

        // Then
        Assert.AreEqual(BusinessDomainStatus.Active, domain.Status);
        var raised = domain.DomainEvents!.OfType<CatalogEntityRestoredDomainEvent>().Single();
        Assert.AreEqual("business-domain", raised.EntityType);
    }

    [TestMethod]
    public void Restore_WhenNotArchived_Throws()
    {
        // Given
        var domain = CreateDomain();

        // When
        var restore = () => domain.Restore(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(restore);
    }

    [TestMethod]
    public void ChangeOwner_RaisesCatalogEntityOwnerChangedDomainEvent_WithOldAndNewOwnerIds()
    {
        // Given
        var oldOwnerId = Guid.CreateVersion7();
        var newOwnerId = Guid.CreateVersion7();
        var domain = CreateDomain(ownerId: oldOwnerId);
        domain.ClearDomainEvents();

        // When
        domain.ChangeOwner(newOwnerId, Guid.CreateVersion7());

        // Then
        var raised = domain.DomainEvents!.OfType<CatalogEntityOwnerChangedDomainEvent>().Single();
        Assert.AreEqual(oldOwnerId, raised.OldOwnerId);
        Assert.AreEqual(newOwnerId, raised.NewOwnerId);
        Assert.AreEqual("business-domain", raised.EntityType);
    }

    [TestMethod]
    public void ChangeOwner_WithEmptyOwnerId_Throws()
    {
        // Given
        var domain = CreateDomain();

        // When
        var changeOwner = () => domain.ChangeOwner(Guid.Empty, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(changeOwner);
    }
}
