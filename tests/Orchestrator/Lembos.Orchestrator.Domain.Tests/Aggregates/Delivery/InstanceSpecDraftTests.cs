using Lembos.Core.Delivery;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// A spec draft is a declaration being written section by section — a value corrected, a dependency read instead of
/// hard-coded, a different chart version compared against — so each section is revisable in place.
/// <para>
/// Nothing here checks values against the blueprint: that is a cross-aggregate question answered by the draft's
/// readiness and at publish. Refusing to save a half-written draft would stop an author on the way to a shape that is
/// fine.
/// </para>
/// </summary>
[TestClass]
public class InstanceSpecDraftTests
{
    private static EntityRef ABlueprintVersion() =>
        EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());

    private static EntityRef AnEnvironment() => EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());

    private static InstanceSpec CreateSpec(InstanceSpecType type = InstanceSpecType.Component) =>
        new(type,
            EntityRef.To(type == InstanceSpecType.Component ? CatalogEntityTypes.Component : CatalogEntityTypes.Resource,
                Guid.CreateVersion7()),
            Guid.CreateVersion7(), null);

    private static InstanceSpecVersion Draft(InstanceSpec spec, string tag = "1.0.0", Guid? copyFrom = null) =>
        spec.StartDraftVersion(tag, ABlueprintVersion(), copyFrom, null, null);

    // Why: the values are what an author iterates on, so revising them must leave one row under one tag rather than a
    // trail of abandoned tags.
    [TestMethod]
    public void SettingInputs_ReplacesThemInPlace()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);
        spec.SetDraftInputs(draft.Id, [InputValue.Literal("replicas", "1")], null, null, null);

        // When
        spec.SetDraftInputs(draft.Id, [InputValue.Literal("replicas", "3")], null, null, null);

        // Then
        Assert.HasCount(1, spec.Versions);
        Assert.AreEqual(new LiteralExpression("3"), draft.FindValue("replicas")!.Expression);
    }

    // Why: an author comparing two versions of a chart picks one, sees what it asks for, and changes their mind. The
    // values stay as written, so switching back loses nothing — the readiness says which no longer fit.
    [TestMethod]
    public void SettingTheBlueprint_RepointsTheDraftAndKeepsItsValues()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);
        spec.SetDraftInputs(draft.Id, [InputValue.Literal("replicas", "2")], null, null, null);
        var newer = ABlueprintVersion();

        // When
        spec.SetDraftBlueprint(draft.Id, newer, null);

        // Then
        Assert.AreEqual(newer, draft.BlueprintVersionRef);
        Assert.AreEqual(new LiteralExpression("2"), draft.FindValue("replicas")!.Expression);
    }

    // Why: a spec version is written against a blueprint version and nothing else. A ref of the wrong type would make
    // "which schema did this pass" unanswerable.
    [TestMethod]
    public void BuiltAgainstSomethingOtherThanABlueprintVersion_IsRefused()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);

        // When
        var repoint = () => spec.SetDraftBlueprint(
            draft.Id, EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7()), null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(repoint);
    }

    // Why: a draft started from another version is that version's content under the schema the author chose — the
    // copy must not carry the seed's blueprint version back in, or the sheet's choice would be silently ignored.
    [TestMethod]
    public void StartingFromAVersion_CopiesItsContentUnderTheChosenBlueprintVersion()
    {
        // Given
        var spec = CreateSpec();
        var environment = AnEnvironment();
        var published = spec.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), null, null, [InputValue.Literal("replicas", "2")],
            intent: new PlacementIntent([
                new PlacementIntentEntry(environment, ["default"], [InputValue.Literal("replicas", "5")])
            ]));
        var chosen = ABlueprintVersion();

        // When
        var draft = spec.StartDraftVersion("1.1.0", chosen, published.Id, null, null);

        // Then
        Assert.AreEqual(chosen, draft.BlueprintVersionRef);
        Assert.AreEqual(new LiteralExpression("2"), draft.FindValue("replicas")!.Expression);
        Assert.AreEqual(new LiteralExpression("5"), draft.Intent!.EntryFor(environment)!.InputOverrides.Single().Expression);
        Assert.AreEqual(VersionStatus.Draft, draft.Status);
    }

    // Why: delivery and inputs are separate sheets, so saving where a draft runs must not wipe what an environment it
    // still runs in overrides — and an environment dropped from the placement takes its overrides with it, since
    // nothing would read them.
    [TestMethod]
    public void SettingDelivery_KeepsTheOverridesOfEnvironmentsStillPlaced()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);
        var kept = AnEnvironment();
        var dropped = AnEnvironment();
        spec.SetDraftDelivery(draft.Id, [(kept, ["default"], null), (dropped, ["default"], null)], null, null);
        spec.SetDraftInputs(draft.Id, null, new Dictionary<EntityRef, IReadOnlyList<InputValue>>
        {
            [kept] = [InputValue.Literal("replicas", "4")],
            [dropped] = [InputValue.Literal("replicas", "1")]
        }, null, null);

        // When
        spec.SetDraftDelivery(draft.Id, [(kept, ["default", "canary"], null)], null, null);

        // Then
        var entry = draft.Intent!.Entries.Single();
        Assert.AreEqual(kept, entry.EnvironmentRef);
        Assert.AreEqual(new LiteralExpression("4"), entry.InputOverrides.Single().Expression);
    }

    // Why: a value reads the version's, then its environment's, then its slot's — the nearest layer wins — and a slot
    // that says nothing reads its environment's, so a slot layer only ever narrows what is already said.
    [TestMethod]
    public void ASlotReadsTheNearestLayer()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);
        var prod = AnEnvironment();
        spec.SetDraftDelivery(draft.Id, [(prod, ["eu-west", "eu-north"], null)], null, null);

        // When
        spec.SetDraftInputs(draft.Id, [InputValue.Literal("replicas", "1"), InputValue.Literal("tier", "\"small\"")],
            new Dictionary<EntityRef, IReadOnlyList<InputValue>> { [prod] = [InputValue.Literal("replicas", "3")] },
            new Dictionary<(EntityRef, string), IReadOnlyList<InputValue>> { [(prod, "eu-west")] = [InputValue.Literal("replicas", "5")] },
            null);

        // Then
        Assert.AreEqual(new LiteralExpression("5"), draft.ValuesFor(prod, "eu-west").Single(value => value.Name == "replicas").Expression);
        Assert.AreEqual(new LiteralExpression("3"), draft.ValuesFor(prod, "eu-north").Single(value => value.Name == "replicas").Expression);
        Assert.AreEqual(new LiteralExpression("\"small\""), draft.ValuesFor(prod, "eu-west").Single(value => value.Name == "tier").Expression);
    }

    // Why: a layer an author adds is where they put it until they remove it — one that vanished the moment it said
    // nothing would leave them adding it again before every value.
    [TestMethod]
    public void ALayerSayingNothing_IsKept_AndSurvivesWhereItRuns()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);
        var prod = AnEnvironment();
        spec.SetDraftDelivery(draft.Id, [(prod, ["eu-west", "eu-north"], null)], null, null);

        // When
        spec.SetDraftInputs(draft.Id, null,
            new Dictionary<EntityRef, IReadOnlyList<InputValue>> { [prod] = [] },
            new Dictionary<(EntityRef, string), IReadOnlyList<InputValue>> { [(prod, "eu-west")] = [] },
            null);
        spec.SetDraftDelivery(draft.Id, [(prod, ["eu-west"], null)], null, null);

        // Then
        var entry = draft.Intent!.Entries.Single();
        Assert.IsTrue(entry.HasEnvironmentLayer);
        Assert.IsTrue(entry.SlotOverrides.ContainsKey("eu-west"));
    }

    // Why: the delivery section is sent whole, so a stage's own order is what it says each time, and a slot added to it
    // goes last; and a section that does not speak of the order — the inputs — leaves it as it was (ADR015).
    [TestMethod]
    public void AStagesOwnOrder_IsWhatTheDeliverySays_AndSurvivesTheInputs()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);
        var prod = AnEnvironment();

        // When
        spec.SetDraftDelivery(draft.Id, [(prod, ["eu-west", "eu-north", "us-east"], [["eu-west", "eu-north"]])], null, null);
        spec.SetDraftInputs(draft.Id, [InputValue.Literal("replicas", "1")],
            new Dictionary<EntityRef, IReadOnlyList<InputValue>> { [prod] = [InputValue.Literal("replicas", "3")] }, null, null);

        // Then
        var rounds = draft.Intent!.Entries.Single().SlotRounds!;
        Assert.HasCount(2, rounds);
        Assert.AreSequenceEqual(["eu-west", "eu-north"], [.. rounds[0]]);
        Assert.AreSequenceEqual(["us-east"], [.. rounds[1]]);

        // When the author goes back to the environment's order
        spec.SetDraftDelivery(draft.Id, [(prod, ["eu-west", "eu-north", "us-east"], null)], null, null);

        // Then
        Assert.IsNull(draft.Intent!.Entries.Single().SlotRounds);
    }

    // Why: an override for a slot the version does not run in would be saved and never read — the author would believe
    // a value applies that never does.
    [TestMethod]
    public void AnOverrideForASlotNotPlacedIn_IsRefused()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);
        var prod = AnEnvironment();
        spec.SetDraftDelivery(draft.Id, [(prod, ["eu-west"], null)], null, null);

        // When
        var set = () => spec.SetDraftInputs(draft.Id, null, null,
            new Dictionary<(EntityRef, string), IReadOnlyList<InputValue>> { [(prod, "eu-north")] = [InputValue.Literal("replicas", "5")] },
            null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(set);
    }

    // Why: placement and inputs are separate sheets, so saving where a draft runs keeps what a slot it still runs in
    // overrides, and a slot dropped takes its overrides with it.
    [TestMethod]
    public void SettingDelivery_KeepsTheOverridesOfSlotsStillPlaced()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);
        var prod = AnEnvironment();
        spec.SetDraftDelivery(draft.Id, [(prod, ["eu-west", "eu-north"], null)], null, null);
        spec.SetDraftInputs(draft.Id, null, null, new Dictionary<(EntityRef, string), IReadOnlyList<InputValue>>
        {
            [(prod, "eu-west")] = [InputValue.Literal("replicas", "5")],
            [(prod, "eu-north")] = [InputValue.Literal("replicas", "2")]
        }, null);

        // When
        spec.SetDraftDelivery(draft.Id, [(prod, ["eu-west"], null)], null, null);

        // Then
        var entry = draft.Intent!.Entries.Single();
        Assert.AreEqual(new LiteralExpression("5"), entry.OverridesFor("eu-west").Single().Expression);
        Assert.IsFalse(entry.SlotOverrides.ContainsKey("eu-north"));
    }

    // Why: an override for an environment the version does not place in would be saved and never read — the author
    // would believe a value applies that never does.
    [TestMethod]
    public void AnOverrideForAnEnvironmentNotPlacedIn_IsRefused()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);

        // When
        var set = () => spec.SetDraftInputs(draft.Id, null, new Dictionary<EntityRef, IReadOnlyList<InputValue>>
        {
            [AnEnvironment()] = [InputValue.Literal("replicas", "4")]
        }, null, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(set);
    }

    // Why: a component running in production against spec version 3 must keep resolving to version 3 even after
    // version 4 is written, or a config change would take effect on the next unrelated deployment.
    [TestMethod]
    public void APublishedVersion_CannotBeChanged()
    {
        // Given
        var spec = CreateSpec();
        var published = spec.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), null, null, [InputValue.Literal("replicas", "1")]);

        // When
        var set = () => spec.SetDraftInputs(published.Id, [InputValue.Literal("replicas", "9")], null, null, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(set);
        Assert.AreEqual(new LiteralExpression("1"), published.FindValue("replicas")!.Expression);
    }

    // Why: a property is filled once — a second value is either a correction the author forgot to make in place or a
    // mistake, and the platform cannot tell which.
    [TestMethod]
    public void SettingInputs_StillRefusesADuplicateValue()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);

        // When
        var set = () => spec.SetDraftInputs(
            draft.Id, [InputValue.Literal("replicas", "1"), InputValue.Literal("replicas", "2")], null, null, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(set);
    }

    // Why: retention is what stands between a resolver and a database with data in it; a component has none, and
    // offering it one would invite protection on something whose removal destroys nothing.
    [TestMethod]
    public void Retention_IsRefusedOnAComponentDraft()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);

        // When
        var set = () => spec.SetDraftRetention(draft.Id, RetentionPolicy.Protected, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(set);
    }

    // Why: a draft exists from its first sheet, so a mistyped tag must be correctable without discarding the work.
    [TestMethod]
    public void RenamingADraft_ChangesItsTag()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec, "1.0.0");

        // When
        spec.RenameDraftVersion(draft.Id, "1.0.1", null);

        // Then
        Assert.AreEqual("1.0.1", draft.VersionTag);
    }

    // Why: saving a sheet unchanged is not an amendment, and recording one would make the history say a draft was
    // edited when nothing a reader could tell apart changed.
    [TestMethod]
    public void SavingASectionUnchanged_RaisesNoAmendment()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec);
        spec.SetDraftInputs(draft.Id, [InputValue.Literal("replicas", "1")], null, null, null);
        spec.ClearDomainEvents();

        // When
        spec.SetDraftInputs(draft.Id, [InputValue.Literal("replicas", "1")], null, null, null);

        // Then
        Assert.IsEmpty((spec.DomainEvents ?? []).OfType<InstanceSpecVersionAmendedDomainEvent>());
    }

    // Why: discard is removal rather than withdrawal, so an abandoned draft does not keep its tag reserved forever.
    [TestMethod]
    public void DiscardingADraft_RemovesItAndFreesTheTag()
    {
        // Given
        var spec = CreateSpec();
        var draft = Draft(spec, "1.4.0");

        // When
        spec.DiscardDraftVersion(draft.Id, null);
        var reused = Draft(spec, "1.4.0");

        // Then
        Assert.HasCount(1, spec.Versions);
        Assert.AreNotEqual(draft.Id, reused.Id);
    }
}
