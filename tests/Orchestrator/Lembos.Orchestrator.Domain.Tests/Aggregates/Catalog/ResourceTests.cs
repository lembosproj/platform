using Lembos.Core.Catalog;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Catalog;

/// <summary>
/// Resource carries exactly one status axis: Status (Active/Archived — the catalog
/// lifecycle every Catalog type has its own version of). It is purely definitional and
/// symmetric with Component: a resource's provisioning state and pinned blueprint
/// version differ per environment, so they live on Delivery's WorkloadInstance rather than on
/// this single declaration.
/// </summary>
[TestClass]
public class ResourceTests
{
    private static QualifiedName Name(string name = "postgres-primary") =>
        QualifiedName.In("payments", name);

    private static Resource CreateResource(
        Guid? ownerId = null,
        Guid? softwareSystemId = null,
        Guid? blueprintId = null,
        BlueprintType blueprintType = BlueprintType.Resource,
        IEnumerable<CatalogDependency>? dependencies = null,
        CatalogMetadata? metadata = null) =>
        new(
            name: Name(),
            ownerId: ownerId ?? Guid.CreateVersion7(),
            blueprintId: blueprintId ?? Guid.CreateVersion7(),
            blueprintType: blueprintType,
            softwareSystemId: softwareSystemId ?? Guid.CreateVersion7(),
            dependencies: dependencies,
            metadata: metadata,
            createdById: null);

    // ── Construction ──

    [TestMethod]
    public void Constructor_WithValidArguments_SetsDefaultsAndRaisesCreatedEventWithPayload()
    {
        // Given
        var ownerId = Guid.CreateVersion7();
        var softwareSystemId = Guid.CreateVersion7();

        // When
        var resource = CreateResource(ownerId, softwareSystemId);

        // Then
        Assert.AreEqual("payments/postgres-primary", resource.Name.ToString());
        Assert.AreEqual(ownerId, resource.OwnerId);
        Assert.AreEqual(softwareSystemId, resource.SoftwareSystemId);
        Assert.AreEqual(ResourceStatus.Active, resource.Status);
        Assert.AreEqual(1, resource.ConcurrencyToken);

        var raised = resource.DomainEvents!.OfType<ResourceCreatedDomainEvent>().Single();
        Assert.AreEqual("payments/postgres-primary", raised.Name);
        Assert.AreEqual(softwareSystemId, raised.SoftwareSystemId);
    }

    // Why: creating a Resource is a purely definitional act. It must raise no
    // provisioning-related event, because nothing about provisioning is decidable
    // without an environment — the guard against provisioning intent leaking back
    // onto this aggregate.
    [TestMethod]
    public void Constructor_RaisesOnlyResourceCreated_AndNoResourceRunIntent()
    {
        // Given / When
        var resource = CreateResource();

        // Then
        Assert.HasCount(1, resource.DomainEvents ?? []);
        Assert.IsNotEmpty(resource.DomainEvents!.OfType<ResourceCreatedDomainEvent>());
    }

    [TestMethod]
    public void ToRef_ProducesResourceTypeReference()
    {
        // Given
        var resource = CreateResource();

        // When / Then
        Assert.AreEqual("resource", resource.ToRef().Type);
        Assert.AreEqual(resource.Id, resource.ToRef().Id);
    }

    [TestMethod]
    public void Constructor_WithNullName_Throws()
    {
        // Given / When
        var construct = () => new Resource(
            name: null!, ownerId: Guid.CreateVersion7(), blueprintId: Guid.CreateVersion7(),
            blueprintType: BlueprintType.Resource,
            softwareSystemId: Guid.CreateVersion7(), dependencies: null, metadata: null, createdById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: Owner is the shared CatalogEntity invariant — an unowned resource cannot
    // be authorized against.
    [TestMethod]
    public void Constructor_WithEmptyOwner_Throws()
    {
        // Given / When
        var construct = () => CreateResource(ownerId: Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: Lembos is system-centric — System is the mandatory navigation root for
    // Resource (unlike Api, which keeps an optional system).
    [TestMethod]
    public void Constructor_WithEmptySystemId_Throws()
    {
        // Given / When
        var construct = () => CreateResource(softwareSystemId: Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // ── Dependencies ──

    [TestMethod]
    public void Constructor_WithResourceDependency_IsAccepted()
    {
        // Given
        var otherResource = Guid.CreateVersion7();

        // When
        var resource = CreateResource(dependencies: [CatalogDependency.OnResource(otherResource)]);

        // Then
        Assert.AreEqual(otherResource, resource.Dependencies.Single().Target.Id);
    }

    // Why: a Resource is not code, so it cannot consume an Api or need a Component.
    // Rejecting those types rather than storing and ignoring them keeps the
    // dependency graph honest about what it means.
    [TestMethod]
    public void ReplaceDependencies_WithNonResourceTarget_Throws()
    {
        // Given
        var resource = CreateResource();

        // When
        var consumeApi = () => resource.ReplaceDependencies(
            [CatalogDependency.Consumes(Guid.CreateVersion7())], Guid.CreateVersion7());
        var needComponent = () => resource.ReplaceDependencies(
            [CatalogDependency.OnComponent(Guid.CreateVersion7())], Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(consumeApi);
        Assert.ThrowsExactly<OrchestratorDomainException>(needComponent);
    }

    [TestMethod]
    public void ReplaceDependencies_WithSelfDependency_Throws()
    {
        // Given
        var resource = CreateResource();

        // When
        var dependOnSelf = () => resource.ReplaceDependencies(
            [CatalogDependency.OnResource(resource.Id)], Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(dependOnSelf);
    }

    [TestMethod]
    public void ReplaceDependencies_WhenChanged_RaisesEventWithBothSides()
    {
        // Given
        var oldTarget = Guid.CreateVersion7();
        var newTarget = Guid.CreateVersion7();
        var resource = CreateResource(dependencies: [CatalogDependency.OnResource(oldTarget)]);
        resource.ClearDomainEvents();

        // When
        resource.ReplaceDependencies([CatalogDependency.OnResource(newTarget)], Guid.CreateVersion7());

        // Then
        var raised = resource.DomainEvents!.OfType<ResourceDependenciesChangedDomainEvent>().Single();
        Assert.Contains(oldTarget.ToString(), raised.OldDependencies[0]);
        Assert.Contains(newTarget.ToString(), raised.NewDependencies[0]);
    }

    // ── ChangeType / ChangeSoftwareSystem ──

    [TestMethod]
    public void ChangeBlueprint_ToDifferentValue_RaisesEventWithOldAndNew()
    {
        // Given
        var oldBlueprintId = Guid.CreateVersion7();
        var newBlueprintId = Guid.CreateVersion7();
        var resource = CreateResource(blueprintId: oldBlueprintId);
        resource.ClearDomainEvents();

        // When
        resource.ChangeBlueprint(newBlueprintId, BlueprintType.Resource, Guid.CreateVersion7());

        // Then
        var raised = resource.DomainEvents!.OfType<ResourceBlueprintChangedDomainEvent>().Single();
        Assert.AreEqual(oldBlueprintId, raised.OldBlueprintId);
        Assert.AreEqual(newBlueprintId, raised.NewBlueprintId);
    }

    [TestMethod]
    public void Constructor_WithEmptyBlueprintId_Throws()
    {
        // Given / When
        var construct = () => CreateResource(blueprintId: Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: a Resource cannot load the Blueprint aggregate, so the caller reports its type. Without
    // this check a component blueprint could be attached to a resource and provisioning would run the
    // wrong blueprint.
    [TestMethod]
    public void Constructor_WithANonResourceBlueprint_Throws()
    {
        // Given / When
        var construct = () => CreateResource(blueprintType: BlueprintType.Component);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void ChangeBlueprint_ToANonResourceBlueprint_Throws()
    {
        // Given
        var resource = CreateResource();

        // When
        var change = () => resource.ChangeBlueprint(
            Guid.CreateVersion7(), BlueprintType.Component, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    [TestMethod]
    public void ChangeSystem_ToDifferentValue_RaisesEventWithOldAndNew()
    {
        // Given
        var oldSoftwareSystemId = Guid.CreateVersion7();
        var newSoftwareSystemId = Guid.CreateVersion7();
        var resource = CreateResource(softwareSystemId: oldSoftwareSystemId);
        resource.ClearDomainEvents();

        // When
        resource.ChangeSoftwareSystem(newSoftwareSystemId, Guid.CreateVersion7());

        // Then
        var raised = resource.DomainEvents!.OfType<ResourceSoftwareSystemChangedDomainEvent>().Single();
        Assert.AreEqual(oldSoftwareSystemId, raised.OldSoftwareSystemId);
        Assert.AreEqual(newSoftwareSystemId, raised.NewSoftwareSystemId);
    }

    [TestMethod]
    public void ChangeSystem_ToEmpty_Throws()
    {
        // Given
        var resource = CreateResource();

        // When
        var change = () => resource.ChangeSoftwareSystem(Guid.Empty, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    [TestMethod]
    public void ChangeSystem_ToSameValue_IsNoOp()
    {
        // Given
        var softwareSystemId = Guid.CreateVersion7();
        var resource = CreateResource(softwareSystemId: softwareSystemId);
        resource.ClearDomainEvents();

        // When
        resource.ChangeSoftwareSystem(softwareSystemId, Guid.CreateVersion7());

        // Then
        Assert.IsEmpty(resource.DomainEvents ?? []);
    }

    // Why: every Catalog mutation must be attributable to an acting user — an empty
    // actor would leave the change unaccountable in the audit trail.
    [TestMethod]
    public void ChangeSystem_WithEmptyActor_Throws()
    {
        // Given
        var resource = CreateResource();

        // When
        var change = () => resource.ChangeSoftwareSystem(Guid.CreateVersion7(), Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    // ── Archive / Restore / ChangeOwner ──
    // Status (Active/Archived) is Resource's whole lifecycle. Whether it is provisioned,
    // and at which blueprint version, is a per-environment question answered by
    // Delivery's WorkloadInstance — so there is no second axis here to cover.

    [TestMethod]
    public void Archive_RaisesCatalogEntityArchivedDomainEvent_WithResourceEntityType()
    {
        // Given
        var resource = CreateResource();
        resource.ClearDomainEvents();

        // When
        resource.Archive(Guid.CreateVersion7());

        // Then
        Assert.AreEqual(ResourceStatus.Archived, resource.Status);
        var raised = resource.DomainEvents!.OfType<CatalogEntityArchivedDomainEvent>().Single();
        Assert.AreEqual("resource", raised.EntityType);
    }

    [TestMethod]
    public void Archive_WhenAlreadyArchived_Throws()
    {
        // Given
        var resource = CreateResource();
        resource.Archive(Guid.CreateVersion7());

        // When
        var archiveAgain = () => resource.Archive(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(archiveAgain);
    }

    [TestMethod]
    public void Restore_RaisesCatalogEntityRestoredDomainEvent_WithResourceEntityType()
    {
        // Given
        var resource = CreateResource();
        resource.Archive(Guid.CreateVersion7());
        resource.ClearDomainEvents();

        // When
        resource.Restore(Guid.CreateVersion7());

        // Then
        Assert.AreEqual(ResourceStatus.Active, resource.Status);
        var raised = resource.DomainEvents!.OfType<CatalogEntityRestoredDomainEvent>().Single();
        Assert.AreEqual("resource", raised.EntityType);
    }

    [TestMethod]
    public void Restore_WhenNotArchived_Throws()
    {
        // Given
        var resource = CreateResource();

        // When
        var restore = () => resource.Restore(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(restore);
    }

    [TestMethod]
    public void ChangeOwner_RaisesCatalogEntityOwnerChangedDomainEvent_WithOldAndNewOwnerIds()
    {
        // Given
        var oldOwnerId = Guid.CreateVersion7();
        var newOwnerId = Guid.CreateVersion7();
        var resource = CreateResource(ownerId: oldOwnerId);
        resource.ClearDomainEvents();

        // When
        resource.ChangeOwner(newOwnerId, Guid.CreateVersion7());

        // Then
        var raised = resource.DomainEvents!.OfType<CatalogEntityOwnerChangedDomainEvent>().Single();
        Assert.AreEqual(oldOwnerId, raised.OldOwnerId);
        Assert.AreEqual(newOwnerId, raised.NewOwnerId);
        Assert.AreEqual("resource", raised.EntityType);
    }

    [TestMethod]
    public void ChangeOwner_WithEmptyOwnerId_Throws()
    {
        // Given
        var resource = CreateResource();

        // When
        var changeOwner = () => resource.ChangeOwner(Guid.Empty, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(changeOwner);
    }
}
