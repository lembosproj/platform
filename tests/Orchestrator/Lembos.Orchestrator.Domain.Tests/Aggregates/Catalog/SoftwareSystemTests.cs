using Lembos.Core.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.SoftwareSystems;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Catalog;

/// <summary>
/// System groups Components, Apis, and Resources into a capability. Its Domain is
/// optional — a system can exist before anyone has decided which business area owns
/// it — which is why ChangeBusinessDomain accepts null.
/// </summary>
[TestClass]
public class SoftwareSystemTests
{
    private static QualifiedName Name(string name = "checkout") =>
        QualifiedName.In("payments", name);

    private static SoftwareSystem CreateSystem(
        Guid? ownerId = null,
        Guid? businessDomainId = null,
        CatalogMetadata? metadata = null) =>
        new(
            name: Name(),
            ownerId: ownerId ?? Guid.CreateVersion7(),
            businessDomainId: businessDomainId,
            metadata: metadata,
            createdById: null);

    // ── Construction ──

    [TestMethod]
    public void Constructor_WithValidArguments_SetsDefaultsAndRaisesCreatedEventWithPayload()
    {
        // Given
        var ownerId = Guid.CreateVersion7();
        var businessDomainId = Guid.CreateVersion7();

        // When
        var system = CreateSystem(ownerId, businessDomainId: businessDomainId);

        // Then
        Assert.AreEqual("payments/checkout", system.Name.ToString());
        Assert.AreEqual(ownerId, system.OwnerId);
        Assert.AreEqual(businessDomainId, system.BusinessDomainId);
        Assert.AreEqual(SoftwareSystemStatus.Active, system.Status);
        Assert.AreEqual(1, system.ConcurrencyToken);

        var raised = system.DomainEvents!.OfType<SoftwareSystemCreatedDomainEvent>().Single();
        Assert.AreEqual("payments/checkout", raised.Name);
        Assert.AreEqual(businessDomainId, raised.BusinessDomainId);
    }

    [TestMethod]
    public void ToRef_ProducesSystemTypeReference()
    {
        // Given
        var system = CreateSystem();

        // When / Then
        Assert.AreEqual("software-system", system.ToRef().Type);
        Assert.AreEqual(system.Id, system.ToRef().Id);
    }

    [TestMethod]
    public void Constructor_WithNullName_Throws()
    {
        // Given / When
        var construct = () => new SoftwareSystem(
            name: null!, ownerId: Guid.CreateVersion7(),
            businessDomainId: null, metadata: null, createdById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void Constructor_WithEmptyOwner_Throws()
    {
        // Given / When
        var construct = () => CreateSystem(ownerId: Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: unlike Component, System's Domain is optional — a system can be catalogued
    // before its business area is decided. Rejecting a null domain here would force
    // teams to invent a placeholder domain.
    [TestMethod]
    public void Constructor_WithoutDomain_IsAccepted()
    {
        // Given / When
        var system = CreateSystem(businessDomainId: null);

        // Then
        Assert.IsNull(system.BusinessDomainId);
        Assert.AreEqual(SoftwareSystemStatus.Active, system.Status);
    }

    // ── ChangeType / ChangeBusinessDomain ──

    [TestMethod]
    public void ChangeBusinessDomain_ToDifferentValue_RaisesEventWithOldAndNew()
    {
        // Given
        var oldBusinessDomainId = Guid.CreateVersion7();
        var newBusinessDomainId = Guid.CreateVersion7();
        var system = CreateSystem(businessDomainId: oldBusinessDomainId);
        system.ClearDomainEvents();

        // When
        system.ChangeBusinessDomain(newBusinessDomainId, Guid.CreateVersion7());

        // Then
        var raised = system.DomainEvents!.OfType<SoftwareSystemBusinessDomainChangedDomainEvent>().Single();
        Assert.AreEqual(oldBusinessDomainId, raised.OldBusinessDomainId);
        Assert.AreEqual(newBusinessDomainId, raised.NewBusinessDomainId);
    }

    // Why: detaching a system from its domain is legal, and the event has to record
    // which domain it left.
    [TestMethod]
    public void ChangeBusinessDomain_ToNull_Detaches()
    {
        // Given
        var oldBusinessDomainId = Guid.CreateVersion7();
        var system = CreateSystem(businessDomainId: oldBusinessDomainId);
        system.ClearDomainEvents();

        // When
        system.ChangeBusinessDomain(null, Guid.CreateVersion7());

        // Then
        Assert.IsNull(system.BusinessDomainId);
        var raised = system.DomainEvents!.OfType<SoftwareSystemBusinessDomainChangedDomainEvent>().Single();
        Assert.AreEqual(oldBusinessDomainId, raised.OldBusinessDomainId);
        Assert.IsNull(raised.NewBusinessDomainId);
    }

    [TestMethod]
    public void ChangeBusinessDomain_ToSameValue_IsNoOp()
    {
        // Given
        var businessDomainId = Guid.CreateVersion7();
        var system = CreateSystem(businessDomainId: businessDomainId);
        system.ClearDomainEvents();

        // When
        system.ChangeBusinessDomain(businessDomainId, Guid.CreateVersion7());

        // Then
        Assert.IsEmpty(system.DomainEvents ?? []);
    }

    [TestMethod]
    public void ChangeBusinessDomain_WithEmptyActor_Throws()
    {
        // Given
        var system = CreateSystem();

        // When
        var change = () => system.ChangeBusinessDomain(Guid.CreateVersion7(), Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    // ── Rename ──

    [TestMethod]
    public void Rename_ToDifferentName_RaisesRenamedEvent()
    {
        // Given
        var system = CreateSystem();
        system.ClearDomainEvents();

        // When
        system.Rename(QualifiedName.In("payments", "checkout-v2"), Guid.CreateVersion7());

        // Then
        var raised = system.DomainEvents!.OfType<CatalogEntityRenamedDomainEvent>().Single();
        Assert.AreEqual("payments/checkout", raised.OldName);
        Assert.AreEqual("payments/checkout-v2", raised.NewName);
        Assert.AreEqual("software-system", raised.EntityType);
    }

    // ── Archive / Restore / ChangeOwner ──

    [TestMethod]
    public void Archive_RaisesCatalogEntityArchivedDomainEvent_WithSoftwareSystemEntityType()
    {
        // Given
        var system = CreateSystem();
        system.ClearDomainEvents();

        // When
        system.Archive(Guid.CreateVersion7());

        // Then
        Assert.AreEqual(SoftwareSystemStatus.Archived, system.Status);
        var raised = system.DomainEvents!.OfType<CatalogEntityArchivedDomainEvent>().Single();
        Assert.AreEqual("software-system", raised.EntityType);
    }

    [TestMethod]
    public void Archive_WhenAlreadyArchived_Throws()
    {
        // Given
        var system = CreateSystem();
        system.Archive(Guid.CreateVersion7());

        // When
        var archiveAgain = () => system.Archive(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(archiveAgain);
    }

    [TestMethod]
    public void Restore_RaisesCatalogEntityRestoredDomainEvent_WithSoftwareSystemEntityType()
    {
        // Given
        var system = CreateSystem();
        system.Archive(Guid.CreateVersion7());
        system.ClearDomainEvents();

        // When
        system.Restore(Guid.CreateVersion7());

        // Then
        Assert.AreEqual(SoftwareSystemStatus.Active, system.Status);
        var raised = system.DomainEvents!.OfType<CatalogEntityRestoredDomainEvent>().Single();
        Assert.AreEqual("software-system", raised.EntityType);
    }

    [TestMethod]
    public void Restore_WhenNotArchived_Throws()
    {
        // Given
        var system = CreateSystem();

        // When
        var restore = () => system.Restore(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(restore);
    }

    [TestMethod]
    public void ChangeOwner_RaisesCatalogEntityOwnerChangedDomainEvent_WithOldAndNewOwnerIds()
    {
        // Given
        var oldOwnerId = Guid.CreateVersion7();
        var newOwnerId = Guid.CreateVersion7();
        var system = CreateSystem(ownerId: oldOwnerId);
        system.ClearDomainEvents();

        // When
        system.ChangeOwner(newOwnerId, Guid.CreateVersion7());

        // Then
        var raised = system.DomainEvents!.OfType<CatalogEntityOwnerChangedDomainEvent>().Single();
        Assert.AreEqual(oldOwnerId, raised.OldOwnerId);
        Assert.AreEqual(newOwnerId, raised.NewOwnerId);
        Assert.AreEqual("software-system", raised.EntityType);
    }

    [TestMethod]
    public void ChangeOwner_WithEmptyOwnerId_Throws()
    {
        // Given
        var system = CreateSystem();

        // When
        var changeOwner = () => system.ChangeOwner(Guid.Empty, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(changeOwner);
    }
}
