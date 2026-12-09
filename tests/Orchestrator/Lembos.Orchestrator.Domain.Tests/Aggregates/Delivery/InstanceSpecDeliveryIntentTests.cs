using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// What a spec version carries once it is the delivery decision rather than a note about values:
/// where it wants to run, which chart it insists on if any, and — for a
/// resource — what may be done to its realisation when intent stops naming it.
/// </summary>
[TestClass]
public class InstanceSpecDeliveryIntentTests
{
    private static EntityRef ABlueprintVersion() =>
        EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());

    private static InstanceSpec CreateSpec(InstanceSpecType type = InstanceSpecType.Component) =>
        new(type,
            EntityRef.To(
                type == InstanceSpecType.Component
                    ? CatalogEntityTypes.Component
                    : CatalogEntityTypes.Resource,
                Guid.CreateVersion7()),
            Guid.CreateVersion7(), null);

    private static readonly EntityRef Production =
        EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());

    private static readonly EntityRef Development =
        EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());

    private static PlacementIntentEntry InProduction(
        string[]? slotNames = null,
        IEnumerable<InputValue>? overrides = null) =>
        new(Production, slotNames ?? ["default"], overrides);

    // ── Placement intent ──

    // Why: an entry is a place, not a rule for finding one. It names one environment and the slots it
    // occupies there, so what a published version means cannot grow as the estate does.
    [TestMethod]
    public void AnEntryNamesAnEnvironmentAndItsSlots()
    {
        var entry = InProduction(["eu-north", "eu-west"]);

        Assert.AreEqual(Production, entry.EnvironmentRef);
        Assert.AreSequenceEqual(["eu-north", "eu-west"], [.. entry.SlotNames]);
        Assert.AreSequenceEqual(
            [SlotReference.In(Production.Id, "eu-north"), SlotReference.In(Production.Id, "eu-west")],
            [.. entry.Slots]);
    }

    // Why: slot names are normalised everywhere else, and a selection that matched "eu-north" but not
    // "EU-North" would place a workload in half the slots its author named.
    [TestMethod]
    public void SlotNamesAreNormalisedTheWaySlotNamesAre()
    {
        var entry = InProduction(["EU-North", " eu-west ", "eu-north"]);

        Assert.AreSequenceEqual(["eu-north", "eu-west"], [.. entry.SlotNames]);
        Assert.IsTrue(entry.Occupies("EU-WEST"));
    }

    // Why: an entry naming no slot asks for nothing while looking like a request. Leaving the
    // environment out of the intent is how "nothing here" is said.
    [TestMethod]
    public void AnEntryMustNameAtLeastOneSlot()
    {
        var none = () => InProduction([]);

        var exception = Assert.ThrowsExactly<OrchestratorDomainException>(none);

        Assert.Contains("names no slot", exception.Message);
    }

    // Why: a slot only exists within an environment, so an entry pointing at anything else names a
    // place that cannot hold one.
    [TestMethod]
    public void AnEntryMustNameAnEnvironment()
    {
        var notAnEnvironment = () => new PlacementIntentEntry(
            EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7()), ["default"]);

        Assert.ThrowsExactly<OrchestratorDomainException>(notAnEnvironment);
    }

    // Why: two entries for one environment would give its slots two lists and two sets of overrides
    // with nothing to choose between them. One entry names every slot it wants there.
    [TestMethod]
    public void OneEnvironmentCannotBeNamedTwice()
    {
        var twice = () => PlacementIntent.Of(InProduction(["eu-west"]), InProduction(["eu-north"]));

        Assert.ThrowsExactly<OrchestratorDomainException>(twice);
    }

    // Why: wanting nowhere is recorded as no intent, not as an empty one. An empty list would be a
    // third state meaning the same as null and reading like a decision.
    [TestMethod]
    public void AnEmptyIntentIsRefused()
    {
        var empty = () => new PlacementIntent([]);

        Assert.ThrowsExactly<OrchestratorDomainException>(empty);
    }

    // Why: an environment the intent does not name is not this version's business. Finding an entry
    // for it would be the "anywhere" selector this intent deliberately does not have.
    [TestMethod]
    public void EntryFor_AnswersOnlyForTheEnvironmentItNames()
    {
        var intent = PlacementIntent.Of(InProduction(["eu-west"]));

        Assert.IsNotNull(intent.EntryFor(Production));
        Assert.IsNull(intent.EntryFor(Development));
    }

    // ── A stage's own order ──

    // Why: rounds are recorded only for the slots the entry occupies, each once and named as slots are named, with a slot
    // no round names in a last round of its own — so what a release reads can never name a slot it does not deploy to,
    // or leave one out (ADR015).
    [TestMethod]
    public void AnEntrysRounds_AreFittedToItsSlots()
    {
        // When
        var entry = new PlacementIntentEntry(Production, ["eu-west", "eu-north", "us-east"],
            slotRounds: [["EU-North", "gone"], ["eu-north", "eu-west"]]);

        // Then
        Assert.HasCount(3, entry.SlotRounds!);
        Assert.AreSequenceEqual(["eu-north"], [.. entry.SlotRounds![0]]);
        Assert.AreSequenceEqual(["eu-west"], [.. entry.SlotRounds[1]]);
        Assert.AreSequenceEqual(["us-east"], [.. entry.SlotRounds[2]]);
        Assert.IsNull(InProduction(["eu-west"]).SlotRounds);
    }

    // Why: two slots in one round go together whichever is written first, but deploying them one after the other is a
    // different version — so the order counts in what the version declares, and the order inside a round does not.
    [TestMethod]
    public void TheRounds_AreWhatTheEntryDeclares_AndTheOrderInsideARoundIsNot()
    {
        // Given
        string[] slots = ["eu-west", "eu-north"];

        // When
        var together = new PlacementIntentEntry(Production, slots, slotRounds: [["eu-west", "eu-north"]]);
        var writtenOtherwise = new PlacementIntentEntry(Production, slots, slotRounds: [["eu-north", "eu-west"]]);
        var inTurn = new PlacementIntentEntry(Production, slots, slotRounds: [["eu-west"], ["eu-north"]]);

        // Then
        Assert.AreEqual(together, writtenOtherwise);
        Assert.AreEqual(together.ToString(), writtenOtherwise.ToString());
        Assert.AreNotEqual(together, inTurn);
        Assert.AreNotEqual(together, new PlacementIntentEntry(Production, slots));
    }

    // ── Per-environment parameter overrides ──

    // Why: this is the value that had no home. The configuration layers answer "this component, every
    // environment" and "this environment, every component", and neither is "this component here".
    [TestMethod]
    public void AnOverrideReplacesTheVersionValueInItsEnvironmentOnly()
    {
        var spec = CreateSpec();

        var version = spec.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), null, null,
            [InputValue.Literal("logLevel", "\"info\""), InputValue.Literal("timeout", "30")],
            intent: PlacementIntent.Of(
                InProduction(overrides: [InputValue.Literal("logLevel", "\"warn\"")]),
                new PlacementIntentEntry(Development, ["default"])));

        var inProduction = version.ValuesFor(Production);
        var inDevelopment = version.ValuesFor(Development);

        Assert.AreEqual(new LiteralExpression("\"warn\""), inProduction.Single(value => value.Name == "logLevel").Expression);
        // The base values an entry does not override survive beside the one it does.
        Assert.AreEqual(new LiteralExpression("30"), inProduction.Single(value => value.Name == "timeout").Expression);
        Assert.AreEqual(new LiteralExpression("\"info\""), inDevelopment.Single(value => value.Name == "logLevel").Expression);
    }

    // Why: overriding a value the version also sets is the point, not a duplicate — but twice within
    // one environment is the same ambiguity the version's own values refuse.
    [TestMethod]
    public void OneParameterCannotBeOverriddenTwiceForOneEnvironment()
    {
        var twice = () => InProduction(overrides:
        [
            InputValue.Literal("replicas", "2"),
            InputValue.Literal("replicas", "3")
        ]);

        var exception = Assert.ThrowsExactly<OrchestratorDomainException>(twice);

        Assert.Contains("once per environment", exception.Message);
    }

    // Why: a version with no intent resolves to its base values unchanged. The override path must not
    // change what it means.
    [TestMethod]
    public void AVersionWithNoIntentResolvesToItsBaseValues()
    {
        var spec = CreateSpec();

        var version = spec.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), null, null,
            [InputValue.Literal("replicas", "1")]);

        var resolved = version.ValuesFor(Production);

        Assert.AreSequenceEqual([.. version.InputValues], [.. resolved]);
    }

    // Why: the hash is what says two versions declare the same thing, and two versions differing only
    // in what production gets deploy different software there.
    [TestMethod]
    public void TwoVersionsDifferingOnlyInAnOverrideHashDifferently()
    {
        var spec = CreateSpec();
        var validatedAgainst = ABlueprintVersion();

        var quiet = spec.DraftNewVersion(
            "1.0.0", validatedAgainst, null, null, null,
            intent: PlacementIntent.Of(InProduction(overrides: [InputValue.Literal("logLevel", "\"info\"")])));

        var loud = spec.DraftNewVersion(
            "1.0.1", validatedAgainst, null, null, null,
            intent: PlacementIntent.Of(InProduction(overrides: [InputValue.Literal("logLevel", "\"debug\"")])));

        Assert.AreNotEqual(quiet.ContentHash, loud.ContentHash);
    }

    // ── Retention ──

    // Why: the safe answer to "may this database be destroyed" is no until somebody says otherwise.
    // A resolver that materialises instances from intent is symmetrically entitled to remove one, and
    // this is the declaration standing in the way.
    [TestMethod]
    public void AResourceIsDeletionProtectedUnlessItSaysOtherwise()
    {
        var spec = CreateSpec(InstanceSpecType.Resource);

        var version = spec.PublishNewVersion("1.0.0", ABlueprintVersion(), null, null);

        Assert.IsNotNull(version.Retention);
        Assert.IsTrue(version.Retention.DeletionProtected);
        Assert.IsFalse(version.Retention.PermitsDecommission);
    }

    // Why: stopping a component destroys nothing, so protection set there would read as a guarantee
    // the platform is not making.
    [TestMethod]
    public void AComponentRefusesARetentionPolicy()
    {
        var spec = CreateSpec();

        var withRetention = () => spec.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), null, null, null,
            retention: RetentionPolicy.Protected);

        Assert.ThrowsExactly<OrchestratorDomainException>(withRetention);
    }

    // Why: zero reads as a considered decision to delete immediately, which is not what an omitted
    // value means. The two have to stay distinguishable.
    [TestMethod]
    public void AZeroGracePeriodIsRefused()
    {
        var zero = () => new RetentionPolicy(false, TimeSpan.Zero, false);

        Assert.ThrowsExactly<OrchestratorDomainException>(zero);
    }

    // ── Content hash ──

    // Why: the hash is what says two versions declare the same thing. A version that wants different
    // environments is not the same declaration however identical its input values are — and before
    // the hash covered intent, the two were indistinguishable.
    [TestMethod]
    public void TwoVersionsDifferingOnlyInIntentHashDifferently()
    {
        var spec = CreateSpec();
        var validatedAgainst = ABlueprintVersion();

        var oneSlot = spec.DraftNewVersion(
            "1.0.0", validatedAgainst, null, null, null,
            intent: PlacementIntent.Of(InProduction(["eu-west"])));

        var twoSlots = spec.DraftNewVersion(
            "1.0.1", validatedAgainst, null, null, null,
            intent: PlacementIntent.Of(InProduction(["eu-west", "eu-north"])));

        Assert.AreNotEqual(oneSlot.ContentHash, twoSlots.ContentHash);
    }

    // Why: same, for a stage's own order. Two versions alike but for whether eu-west and eu-north go together deploy the
    // same build differently, and a reviewer reading "nothing changed" would not look.
    [TestMethod]
    public void TwoVersionsDifferingOnlyInTheirSlotRoundsHashDifferently()
    {
        var spec = CreateSpec();
        var validatedAgainst = ABlueprintVersion();
        string[] slots = ["eu-west", "eu-north"];

        var together = spec.DraftNewVersion("1.0.0", validatedAgainst, null, null, null,
            intent: PlacementIntent.Of(new PlacementIntentEntry(Production, slots, slotRounds: [slots])));
        var inTurn = spec.DraftNewVersion("1.0.1", validatedAgainst, null, null, null,
            intent: PlacementIntent.Of(new PlacementIntentEntry(Production, slots, slotRounds: [["eu-west"], ["eu-north"]])));

        Assert.AreNotEqual(together.ContentHash, inTurn.ContentHash);
    }

    // Why: same, for the blueprint version. Two versions alike in everything but the blueprint version they run deploy
    // different software.
    [TestMethod]
    public void TwoVersionsDifferingOnlyInTheirBlueprintVersionHashDifferently()
    {
        var spec = CreateSpec();

        var one = spec.DraftNewVersion("1.0.0", ABlueprintVersion(), null, null);
        var other = spec.DraftNewVersion("1.0.1", ABlueprintVersion(), null, null);

        Assert.AreNotEqual(one.ContentHash, other.ContentHash);
    }
}
