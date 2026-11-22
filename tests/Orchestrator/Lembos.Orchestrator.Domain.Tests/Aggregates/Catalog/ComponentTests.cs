using Lembos.Core.Catalog;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Catalog;

/// <summary>
/// Component is purely definitional: it declares what a piece of software is and
/// what it needs, never where it runs or at what version. Two changes drive most of
/// what is covered here — the removal of <c>BlueprintVersionId</c> (a single global
/// pin that made per-environment versions inexpressible) and the replacement of
/// four cross-aggregate skip navigations with <see cref="CatalogDependency"/>
/// references.
/// </summary>
[TestClass]
public class ComponentTests
{
    private static QualifiedName Name(string name = "checkout-api") =>
        QualifiedName.In("payments", name);

    private static Component CreateComponent(
        Guid? ownerId = null,
        Guid? softwareSystemId = null,
        Guid? blueprintId = null,
        BlueprintType blueprintType = BlueprintType.Component,
        LifecycleStage? lifecycle = null,
        Guid? parentComponentId = null,
        IEnumerable<CatalogDependency>? dependencies = null,
        CatalogMetadata? metadata = null) =>
        new(
            name: Name(),
            ownerId: ownerId ?? Guid.CreateVersion7(),
            blueprintId: blueprintId ?? Guid.CreateVersion7(),
            blueprintType: blueprintType,
            lifecycle: lifecycle ?? LifecycleStage.Production,
            parentComponentId: parentComponentId,
            softwareSystemId: softwareSystemId ?? Guid.CreateVersion7(),
            dependencies: dependencies,
            metadata: metadata,
            createdById: null);

    // ── Construction ──

    // Why: proves the shared CatalogEntity path (Name/OwnerId/Version) is reached
    // through Component's own constructor, and that the created event now carries
    // the values it records rather than only an id.
    [TestMethod]
    public void Constructor_WithValidArguments_SetsDefaultsAndRaisesCreatedEventWithPayload()
    {
        // Given
        var ownerId = Guid.CreateVersion7();
        var softwareSystemId = Guid.CreateVersion7();

        // When
        var component = CreateComponent(ownerId, softwareSystemId);

        // Then
        Assert.AreEqual("payments/checkout-api", component.Name.ToString());
        Assert.AreEqual(ownerId, component.OwnerId);
        Assert.AreEqual(LifecycleStage.Production, component.Lifecycle);
        Assert.AreEqual(softwareSystemId, component.SoftwareSystemId);
        Assert.AreEqual(ComponentStatus.Active, component.Status);
        Assert.AreEqual(1, component.ConcurrencyToken);

        var raised = component.DomainEvents!.OfType<ComponentCreatedDomainEvent>().Single();
        Assert.AreEqual("payments/checkout-api", raised.Name);
        Assert.AreEqual(softwareSystemId, raised.SoftwareSystemId);
        Assert.AreEqual("production", raised.Lifecycle);
    }

    // Why: Type is what an EntityRef carries, and it has to match the kebab-case
    // vocabulary the domain events use, or a reference to a component would not
    // resolve.
    [TestMethod]
    public void ToRef_ProducesComponentTypeReference()
    {
        // Given
        var component = CreateComponent();

        // When
        var reference = component.ToRef();

        // Then
        Assert.AreEqual("component", reference.Type);
        Assert.AreEqual(component.Id, reference.Id);
        Assert.AreEqual("component", component.EntityType);
    }

    [TestMethod]
    public void Constructor_WithNullName_Throws()
    {
        // Given / When
        var construct = () => new Component(
            name: null!, ownerId: Guid.CreateVersion7(), blueprintId: Guid.CreateVersion7(),
            blueprintType: BlueprintType.Component,
            lifecycle: LifecycleStage.Production, parentComponentId: null,
            softwareSystemId: Guid.CreateVersion7(), dependencies: null, metadata: null, createdById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: Owner is the shared CatalogEntity invariant, and it is load-bearing for
    // authorization — ownership is the layer that decides whether a principal reaches this
    // entity at all, so an unowned component could not be authorized against.
    [TestMethod]
    public void Constructor_WithEmptyOwner_Throws()
    {
        // Given / When
        var construct = () => CreateComponent(ownerId: Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Note: constructed directly rather than through CreateComponent, whose
    // `lifecycle ?? Production` default would substitute a valid stage before the
    // constructor ever saw the null.
    [TestMethod]
    public void Constructor_WithNullLifecycle_Throws()
    {
        // Given / When
        var construct = () => new Component(
            name: Name(), ownerId: Guid.CreateVersion7(), blueprintId: Guid.CreateVersion7(),
            blueprintType: BlueprintType.Component,
            lifecycle: null!, parentComponentId: null, softwareSystemId: Guid.CreateVersion7(),
            dependencies: null, metadata: null, createdById: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: Lembos is system-centric — System is the mandatory navigation root for
    // Component. A component with no system would be unreachable from the catalog's
    // primary navigation path.
    [TestMethod]
    public void Constructor_WithEmptySystemId_Throws()
    {
        // Given / When
        var construct = () => CreateComponent(softwareSystemId: Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // ── Dependencies ──

    // Why: dependencies are references rather than navigations to other aggregate roots,
    // and the three types have to stay distinguishable and independently readable —
    // "what does this provide" is a different question from "what does it need".
    [TestMethod]
    public void Constructor_WithDependencies_SeparatesThemByType()
    {
        // Given
        var providedApi = Guid.CreateVersion7();
        var consumedApi = Guid.CreateVersion7();
        var neededResource = Guid.CreateVersion7();

        // When
        var component = CreateComponent(dependencies:
        [
            CatalogDependency.Provides(providedApi),
            CatalogDependency.Consumes(consumedApi),
            CatalogDependency.OnResource(neededResource)
        ]);

        // Then
        Assert.HasCount(3, component.Dependencies);
        Assert.AreEqual(providedApi, component.ProvidedApis.Single().Target.Id);
        Assert.AreEqual(consumedApi, component.ConsumedApis.Single().Target.Id);
        Assert.AreEqual(neededResource, component.DependsOn.Single().Target.Id);
    }

    // Why: a component depending on itself is a cycle of length one. It would make
    // any dependency traversal — impact analysis, deployment ordering — fail to
    // terminate, so it is rejected where the edge is created.
    [TestMethod]
    public void ReplaceDependencies_WithSelfDependency_Throws()
    {
        // Given
        var component = CreateComponent();

        // When
        var addSelf = () => component.ReplaceDependencies(
            [CatalogDependency.OnComponent(component.Id)], Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(addSelf);
    }

    // Why: duplicate edges say nothing extra and would double-count in any
    // traversal. CatalogDependency is a value object, so Distinct() collapses them
    // structurally rather than by reference.
    [TestMethod]
    public void Constructor_WithDuplicateDependencies_KeepsOne()
    {
        // Given
        var apiId = Guid.CreateVersion7();

        // When
        var component = CreateComponent(dependencies:
        [
            CatalogDependency.Consumes(apiId),
            CatalogDependency.Consumes(apiId)
        ]);

        // Then
        Assert.HasCount(1, component.Dependencies);
    }

    [TestMethod]
    public void ReplaceDependencies_WhenChanged_RaisesEventWithBothSides()
    {
        // Given
        var oldApi = Guid.CreateVersion7();
        var newApi = Guid.CreateVersion7();
        var component = CreateComponent(dependencies: [CatalogDependency.Consumes(oldApi)]);
        component.ClearDomainEvents();

        // When
        component.ReplaceDependencies([CatalogDependency.Consumes(newApi)], Guid.CreateVersion7());

        // Then
        var raised = component.DomainEvents!.OfType<ComponentDependenciesChangedDomainEvent>().Single();
        Assert.HasCount(1, raised.OldDependencies);
        Assert.HasCount(1, raised.NewDependencies);
        Assert.Contains(oldApi.ToString(), raised.OldDependencies[0]);
        Assert.Contains(newApi.ToString(), raised.NewDependencies[0]);
    }

    // Why: re-submitting the same set is what an idempotent client does on retry.
    // Raising an event for it would put a change that never happened into the audit
    // trail.
    [TestMethod]
    public void ReplaceDependencies_WithSameSet_RaisesNothingAndDoesNotTouch()
    {
        // Given
        var apiId = Guid.CreateVersion7();
        var component = CreateComponent(dependencies: [CatalogDependency.Consumes(apiId)]);
        component.ClearDomainEvents();
        var tokenBefore = component.ConcurrencyToken;

        // When
        component.ReplaceDependencies([CatalogDependency.Consumes(apiId)], Guid.CreateVersion7());

        // Then
        Assert.AreEqual(tokenBefore, component.ConcurrencyToken);
        Assert.IsEmpty(component.DomainEvents ?? []);
    }

    [TestMethod]
    public void ReplaceDependencies_WithEmptyActor_Throws()
    {
        // Given
        var component = CreateComponent();

        // When
        var replace = () => component.ReplaceDependencies(null, Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(replace);
    }

    // ── ChangeType / ChangeLifecycle ──

    [TestMethod]
    public void ChangeBlueprint_ToDifferentValue_RaisesEventWithOldAndNew()
    {
        // Given
        var oldBlueprintId = Guid.CreateVersion7();
        var newBlueprintId = Guid.CreateVersion7();
        var component = CreateComponent(blueprintId: oldBlueprintId);
        component.ClearDomainEvents();

        // When
        component.ChangeBlueprint(newBlueprintId, BlueprintType.Component, Guid.CreateVersion7());

        // Then
        var raised = component.DomainEvents!.OfType<ComponentBlueprintChangedDomainEvent>().Single();
        Assert.AreEqual(oldBlueprintId, raised.OldBlueprintId);
        Assert.AreEqual(newBlueprintId, raised.NewBlueprintId);
    }

    [TestMethod]
    public void ChangeBlueprint_ToSameValue_IsNoOp()
    {
        // Given
        var blueprintId = Guid.CreateVersion7();
        var component = CreateComponent(blueprintId: blueprintId);
        component.ClearDomainEvents();

        // When
        component.ChangeBlueprint(blueprintId, BlueprintType.Component, Guid.CreateVersion7());

        // Then
        Assert.IsEmpty(component.DomainEvents ?? []);
    }

    // Why: a Component cannot load the Blueprint aggregate, so the caller reports its type. Without
    // this check a resource blueprint could be attached to a component and every deployment built
    // from it would run the wrong blueprint.
    [TestMethod]
    public void Constructor_WithANonComponentBlueprint_Throws()
    {
        // Given / When
        var construct = () => CreateComponent(blueprintType: BlueprintType.Resource);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    public void ChangeBlueprint_ToANonComponentBlueprint_Throws()
    {
        // Given
        var component = CreateComponent();

        // When
        var change = () => component.ChangeBlueprint(
            Guid.CreateVersion7(), BlueprintType.Environment, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    [TestMethod]
    public void Constructor_WithEmptyBlueprintId_Throws()
    {
        // Given / When
        var construct = () => CreateComponent(blueprintId: Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: Lifecycle is a closed set precisely because governance policies match on
    // it. The event carries the string form so the payload stays flat, but the
    // property stays typed so a policy cannot be defeated by a spelling.
    [TestMethod]
    public void ChangeLifecycle_ToDifferentStage_RaisesEventWithStageValues()
    {
        // Given
        var component = CreateComponent(lifecycle: LifecycleStage.Experimental);
        component.ClearDomainEvents();

        // When
        component.ChangeLifecycle(LifecycleStage.Production, Guid.CreateVersion7());

        // Then
        Assert.AreEqual(LifecycleStage.Production, component.Lifecycle);
        var raised = component.DomainEvents!.OfType<ComponentLifecycleChangedDomainEvent>().Single();
        Assert.AreEqual("experimental", raised.OldLifecycle);
        Assert.AreEqual("production", raised.NewLifecycle);
    }

    [TestMethod]
    public void ChangeLifecycle_ToSameStage_IsNoOp()
    {
        // Given
        var component = CreateComponent(lifecycle: LifecycleStage.Production);
        component.ClearDomainEvents();

        // When
        component.ChangeLifecycle(LifecycleStage.Production, Guid.CreateVersion7());

        // Then
        Assert.IsEmpty(component.DomainEvents ?? []);
    }

    [TestMethod]
    public void ChangeLifecycle_WithEmptyActor_Throws()
    {
        // Given
        var component = CreateComponent();

        // When
        var change = () => component.ChangeLifecycle(LifecycleStage.Beta, Guid.Empty);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    // ── ChangeSoftwareSystem ──

    [TestMethod]
    public void ChangeSystem_ToDifferentValue_RaisesEventWithOldAndNew()
    {
        // Given
        var oldSoftwareSystemId = Guid.CreateVersion7();
        var newSoftwareSystemId = Guid.CreateVersion7();
        var component = CreateComponent(softwareSystemId: oldSoftwareSystemId);
        component.ClearDomainEvents();

        // When
        component.ChangeSoftwareSystem(newSoftwareSystemId, Guid.CreateVersion7());

        // Then
        var raised = component.DomainEvents!.OfType<ComponentSoftwareSystemChangedDomainEvent>().Single();
        Assert.AreEqual(oldSoftwareSystemId, raised.OldSoftwareSystemId);
        Assert.AreEqual(newSoftwareSystemId, raised.NewSoftwareSystemId);
    }

    [TestMethod]
    public void ChangeSystem_ToEmpty_Throws()
    {
        // Given
        var component = CreateComponent();

        // When
        var change = () => component.ChangeSoftwareSystem(Guid.Empty, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(change);
    }

    [TestMethod]
    public void ChangeSystem_ToSameValue_IsNoOp()
    {
        // Given
        var softwareSystemId = Guid.CreateVersion7();
        var component = CreateComponent(softwareSystemId: softwareSystemId);
        component.ClearDomainEvents();

        // When
        component.ChangeSoftwareSystem(softwareSystemId, Guid.CreateVersion7());

        // Then
        Assert.IsEmpty(component.DomainEvents ?? []);
    }

    // ── ChangeParent (cycle check) ──

    // Why: a cycle in the component hierarchy would make any tree walk — rendering the
    // catalog, resolving inherited ownership — fail to terminate. The ancestor chain is
    // passed in because one Component instance cannot see the rest of the hierarchy.
    [TestMethod]
    public void ChangeParent_WhenNewParentIsADescendant_Throws()
    {
        // Given
        var component = CreateComponent();
        var wouldBeParent = Guid.CreateVersion7();

        // When — the intended parent's ancestor chain contains this component,
        // meaning the parent is one of its own descendants
        var reparent = () => component.ChangeParent(
            wouldBeParent, [wouldBeParent, component.Id], Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(reparent);
    }

    [TestMethod]
    public void ChangeParent_ToUnrelatedParent_RaisesEventWithOldAndNew()
    {
        // Given
        var component = CreateComponent();
        var newParentId = Guid.CreateVersion7();
        component.ClearDomainEvents();

        // When
        component.ChangeParent(newParentId, [newParentId], Guid.CreateVersion7());

        // Then
        Assert.AreEqual(newParentId, component.ParentComponentId);
        var raised = component.DomainEvents!.OfType<ComponentParentChangedDomainEvent>().Single();
        Assert.IsNull(raised.OldParentComponentId);
        Assert.AreEqual(newParentId, raised.NewParentComponentId);
    }

    // Why: detaching from a parent passes null, and the cycle check must not fire
    // for it — there is no parent to form a cycle with.
    [TestMethod]
    public void ChangeParent_ToNull_Detaches()
    {
        // Given
        var parentId = Guid.CreateVersion7();
        var component = CreateComponent(parentComponentId: parentId);

        // When
        component.ChangeParent(null, [], Guid.CreateVersion7());

        // Then
        Assert.IsNull(component.ParentComponentId);
    }

    // ── Rename ──

    // Why: renaming was impossible before — Name was `private init`, so no Catalog
    // type could be renamed while Group, Role, User, and Environment all could.
    [TestMethod]
    public void Rename_ToDifferentName_RaisesRenamedEvent()
    {
        // Given
        var component = CreateComponent();
        component.ClearDomainEvents();

        // When
        component.Rename(QualifiedName.In("payments", "checkout-service"), Guid.CreateVersion7());

        // Then
        Assert.AreEqual("payments/checkout-service", component.Name.ToString());
        var raised = component.DomainEvents!.OfType<CatalogEntityRenamedDomainEvent>().Single();
        Assert.AreEqual("payments/checkout-api", raised.OldName);
        Assert.AreEqual("payments/checkout-service", raised.NewName);
        Assert.AreEqual("component", raised.EntityType);
    }

    // Why: the namespace is part of the name, so moving an entity between namespaces
    // is a rename — this is how a component transfers between teams.
    [TestMethod]
    public void Rename_ToDifferentNamespace_IsARename()
    {
        // Given
        var component = CreateComponent();
        component.ClearDomainEvents();

        // When
        component.Rename(QualifiedName.In("checkout", "checkout-api"), Guid.CreateVersion7());

        // Then
        var raised = component.DomainEvents!.OfType<CatalogEntityRenamedDomainEvent>().Single();
        Assert.AreEqual("checkout/checkout-api", raised.NewName);
    }

    [TestMethod]
    public void Rename_ToSameName_IsNoOp()
    {
        // Given
        var component = CreateComponent();
        component.ClearDomainEvents();

        // When
        component.Rename(Name(), Guid.CreateVersion7());

        // Then
        Assert.IsEmpty(component.DomainEvents ?? []);
    }

    // ── Metadata ──

    // Why: the audit trail is built entirely from domain events, so a metadata edit that
    // bumped the concurrency version without raising anything would be invisible in it —
    // and a description or tag change is exactly the sort of edit someone later asks about.
    [TestMethod]
    public void UpdateDescription_RaisesDescriptionChangedEventWithBothValues()
    {
        // Given
        var component = CreateComponent(metadata: new CatalogMetadata("old", null, null));
        component.ClearDomainEvents();

        // When
        component.UpdateDescription("new", Guid.CreateVersion7());

        // Then
        Assert.AreEqual("new", component.Metadata.Description);
        var raised = component.DomainEvents!.OfType<CatalogEntityDescriptionChangedDomainEvent>().Single();
        Assert.AreEqual("old", raised.OldDescription);
        Assert.AreEqual("new", raised.NewDescription);
    }

    [TestMethod]
    public void ReplaceTags_RaisesTagsChangedEventWithBothSets()
    {
        // Given
        var component = CreateComponent(metadata: new CatalogMetadata(null, ["tier-1"], null));
        component.ClearDomainEvents();

        // When
        component.ReplaceTags(["tier-2", "pci"], Guid.CreateVersion7());

        // Then
        var raised = component.DomainEvents!.OfType<CatalogEntityTagsChangedDomainEvent>().Single();
        Assert.AreSequenceEqual(["tier-1"], [.. raised.OldTags]);
        Assert.AreSequenceEqual(["tier-2", "pci"], [.. raised.NewTags], SequenceOrder.InAnyOrder);
    }

    [TestMethod]
    public void ReplaceLinks_RaisesLinksChangedEventCarryingUrls()
    {
        // Given
        var component = CreateComponent();
        component.ClearDomainEvents();

        // When
        component.ReplaceLinks(
            [new EntityLink("https://runbook.example/checkout", "Runbook", null, "runbook")],
            Guid.CreateVersion7());

        // Then
        var raised = component.DomainEvents!.OfType<CatalogEntityLinksChangedDomainEvent>().Single();
        Assert.IsEmpty(raised.OldLinkUrls);
        Assert.AreSequenceEqual(["https://runbook.example/checkout"], [.. raised.NewLinkUrls]);
    }

    // Why: a no-op metadata edit is what an idempotent PUT sends. Diffing rather
    // than raising unconditionally keeps the audit trail free of changes that never
    // happened.
    [TestMethod]
    public void UpdateDescription_WithSameValue_RaisesNothingAndDoesNotTouch()
    {
        // Given
        var component = CreateComponent(metadata: new CatalogMetadata("same", null, null));
        component.ClearDomainEvents();
        var tokenBefore = component.ConcurrencyToken;

        // When
        component.UpdateDescription("same", Guid.CreateVersion7());

        // Then
        Assert.AreEqual(tokenBefore, component.ConcurrencyToken);
        Assert.IsEmpty(component.DomainEvents ?? []);
    }

    // Why: tags are a set, so reordering them is not a change. Treating it as one
    // would produce audit noise every time a client serialized them differently.
    [TestMethod]
    public void ReplaceTags_WithSameTagsReordered_RaisesNothing()
    {
        // Given
        var component = CreateComponent(metadata: new CatalogMetadata(null, ["a", "b"], null));
        component.ClearDomainEvents();

        // When
        component.ReplaceTags(["b", "a"], Guid.CreateVersion7());

        // Then
        Assert.IsEmpty(component.DomainEvents ?? []);
    }

    // ── Archive / Restore / ChangeOwner ──

    [TestMethod]
    public void Archive_RaisesCatalogEntityArchivedDomainEvent_WithComponentEntityType()
    {
        // Given
        var component = CreateComponent();
        component.ClearDomainEvents();

        // When
        component.Archive(Guid.CreateVersion7());

        // Then
        Assert.AreEqual(ComponentStatus.Archived, component.Status);
        var raised = component.DomainEvents!.OfType<CatalogEntityArchivedDomainEvent>().Single();
        Assert.AreEqual("component", raised.EntityType);
    }

    // Why: the transition is strict rather than an idempotent no-op, so a double
    // archive surfaces as a caller error instead of silently succeeding.
    [TestMethod]
    public void Archive_WhenAlreadyArchived_Throws()
    {
        // Given
        var component = CreateComponent();
        component.Archive(Guid.CreateVersion7());

        // When
        var archiveAgain = () => component.Archive(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(archiveAgain);
    }

    [TestMethod]
    public void Restore_RaisesCatalogEntityRestoredDomainEvent_WithComponentEntityType()
    {
        // Given
        var component = CreateComponent();
        component.Archive(Guid.CreateVersion7());
        component.ClearDomainEvents();

        // When
        component.Restore(Guid.CreateVersion7());

        // Then
        Assert.AreEqual(ComponentStatus.Active, component.Status);
        var raised = component.DomainEvents!.OfType<CatalogEntityRestoredDomainEvent>().Single();
        Assert.AreEqual("component", raised.EntityType);
    }

    [TestMethod]
    public void Restore_WhenNotArchived_Throws()
    {
        // Given
        var component = CreateComponent();

        // When
        var restore = () => component.Restore(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(restore);
    }

    [TestMethod]
    public void ChangeOwner_RaisesCatalogEntityOwnerChangedDomainEvent_WithOldAndNewOwnerIds()
    {
        // Given
        var oldOwnerId = Guid.CreateVersion7();
        var newOwnerId = Guid.CreateVersion7();
        var component = CreateComponent(ownerId: oldOwnerId);
        component.ClearDomainEvents();

        // When
        component.ChangeOwner(newOwnerId, Guid.CreateVersion7());

        // Then
        Assert.AreEqual(newOwnerId, component.OwnerId);
        var raised = component.DomainEvents!.OfType<CatalogEntityOwnerChangedDomainEvent>().Single();
        Assert.AreEqual(oldOwnerId, raised.OldOwnerId);
        Assert.AreEqual(newOwnerId, raised.NewOwnerId);
        Assert.AreEqual("component", raised.EntityType);
    }

    [TestMethod]
    public void ChangeOwner_WithEmptyOwnerId_Throws()
    {
        // Given
        var component = CreateComponent();

        // When
        var changeOwner = () => component.ChangeOwner(Guid.Empty, Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(changeOwner);
    }
}
