using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// Placement decides which environments a workload may occupy and in how many slots. Three
/// properties matter most and all are easy to get subtly wrong: the winning rule is the single most
/// specific match rather than the union of all matches, precedence is a total order so the same
/// workload always places the same way, and a deny wins by being more specific rather than by being
/// a deny.
/// </summary>
[TestClass]
public class PlacementResolverTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();
    private static readonly EntityRef ComponentRef =
        EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());
    private static readonly EntityRef SystemRef =
        EntityRef.To(CatalogEntityTypes.SoftwareSystem, Guid.CreateVersion7());

    private static PlacementRule Rule(
        string name,
        WorkloadSelector workload,
        EnvironmentSelector environment,
        PlacementMode mode = PlacementMode.Allow,
        IEnumerable<SlotRef>? allowedSlots = null,
        int priority = 0) =>
        new(QualifiedName.In("lembos", name), OwnerId, workload, environment, mode,
            // No slot list unless a test is about one, which is the ordinary shape of a rule. A Deny
            // refuses one outright, so it never gets one here either.
            mode == PlacementMode.Deny ? null : allowedSlots,
            priority, null, null);

    /// <summary>The one production environment these tests place into, so a slot can be named concretely.</summary>
    private static readonly Guid ProductionId = Guid.CreateVersion7();

    private static SlotRef Slot(string name) => SlotRef.In(ProductionId, name);

    private static WorkloadContext Workload() =>
        new(ComponentRef, SystemRef, null, EntityRef.To("group", OwnerId), BlueprintType.Component);

    private static EnvironmentCandidate Production(params string[] slotNames) =>
        Candidate(ProductionId, slotNames);

    /// <summary>A second production environment, for tests that need two.</summary>
    private static EnvironmentCandidate AnotherProduction(params string[] slotNames) =>
        Candidate(Guid.CreateVersion7(), slotNames);

    private static EnvironmentCandidate Candidate(Guid environmentId, string[] slotNames)
    {
        var slots = slotNames.Length == 0
            ? [SlotDefinition.Default()]
            : slotNames
                .Select(name => new SlotDefinition(name, [SlotDimension.Of("country", name)]))
                .ToList();

        return new EnvironmentCandidate(
            EntityRef.To(DeliveryEntityTypes.Environment, environmentId),
            EnvironmentType.Dedicated,
            EnvironmentStage.Production,
            slots,
            slots.Select(slot => slot.Name).ToHashSet(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
    }

    // ── Matching ──

    // Why: empty selectors are how a platform-wide default is written, so they must match
    // everything rather than nothing.
    [TestMethod]
    public void RulesFor_WithUnrestrictedSelectors_Matches()
    {
        // Given
        var rule = Rule("default", WorkloadSelector.Any, EnvironmentSelector.Any);

        // When
        var applicable = PlacementResolver.RulesFor(Workload(), Production(), [rule]);

        // Then
        Assert.HasCount(1, applicable);
    }

    // Why: a suspended rule must not participate. If it did, suspending one would change nothing
    // about where work may land.
    [TestMethod]
    public void RulesFor_ExcludesSuspendedAndArchivedRules()
    {
        // Given
        var suspended = Rule("suspended", WorkloadSelector.Any, EnvironmentSelector.Any);
        suspended.Suspend("under review", null);

        var archived = Rule("archived", WorkloadSelector.Any, EnvironmentSelector.Any);
        archived.Archive("retired", null);

        // When
        var applicable = PlacementResolver.RulesFor(Workload(), Production(), [suspended, archived]);

        // Then
        Assert.IsEmpty(applicable);
    }

    // Why: the environment selector is half the match. A rule about staging must not govern a
    // production placement, or a guardrail written for one stage would silently apply to another.
    [TestMethod]
    public void RulesFor_ExcludesRulesWhoseStageDiffers()
    {
        // Given
        var staging = Rule("staging-only", WorkloadSelector.Any,
            new EnvironmentSelector(null, null, EnvironmentStage.Staging));

        // When
        var applicable = PlacementResolver.RulesFor(Workload(), Production(), [staging]);

        // Then
        Assert.IsEmpty(applicable);
    }

    // Why: the workload selector is the other half, and naming a system is the ordinary way a team
    // scopes a rule to its own estate.
    [TestMethod]
    public void RulesFor_ExcludesRulesWhoseWorkloadDiffers()
    {
        // Given
        var otherSystem = Rule("other-team",
            new WorkloadSelector(
                null, EntityRef.To(CatalogEntityTypes.SoftwareSystem, Guid.CreateVersion7()),
                null, null, null),
            EnvironmentSelector.Any);

        // When
        var applicable = PlacementResolver.RulesFor(Workload(), Production(), [otherSystem]);

        // Then
        Assert.IsEmpty(applicable);
    }

    // Why: without a deterministic order the answer would depend on storage order, and the same
    // workload could place differently on two runs.
    [TestMethod]
    public void RulesFor_OrdersMoreSpecificRulesFirst()
    {
        // Given
        var broad = Rule("broad", WorkloadSelector.Any, EnvironmentSelector.Any);
        var narrow = Rule("narrow",
            new WorkloadSelector(null, null, ComponentRef, null, null),
            new EnvironmentSelector(null, null, EnvironmentStage.Production));

        // When
        var applicable = PlacementResolver.RulesFor(Workload(), Production(), [broad, narrow]);

        // Then
        Assert.HasCount(2, applicable);
        Assert.AreEqual("narrow", applicable[0].Name.Name);
    }

    // Why: specificity is compared before priority, so a high-priority broad rule cannot outrank a
    // narrow one. Priority only settles genuinely equal claims.
    [TestMethod]
    public void RulesFor_UsesPriorityOnlyToBreakTiesOfEqualSpecificity()
    {
        // Given
        var broadButUrgent = Rule("broad", WorkloadSelector.Any, EnvironmentSelector.Any, priority: 100);
        var narrow = Rule("narrow",
            new WorkloadSelector(null, SystemRef, null, null, null),
            EnvironmentSelector.Any);

        var equalA = Rule("equal-a", WorkloadSelector.Any, EnvironmentSelector.Any, priority: 5);
        var equalB = Rule("equal-b", WorkloadSelector.Any, EnvironmentSelector.Any, priority: 50);

        // When
        var narrowWins = PlacementResolver.RulesFor(Workload(), Production(), [broadButUrgent, narrow]);
        var priorityDecides = PlacementResolver.RulesFor(Workload(), Production(), [equalA, equalB]);

        // Then
        Assert.AreEqual("narrow", narrowWins[0].Name.Name);
        Assert.AreEqual("equal-b", priorityDecides[0].Name.Name);
    }

    // ── Resolution ──

    // Why: unioning would make placement more permissive the more rules exist, so adding a narrow
    // rule to restrict production would instead widen it — the opposite of what its author meant.
    [TestMethod]
    public void ResolveFor_UsesOnlyTheMostSpecificRule_NotTheUnion()
    {
        // Given
        var everywhere = Rule("everywhere", WorkloadSelector.Any, EnvironmentSelector.Any);

        var justGermany = Rule("just-de",
            new WorkloadSelector(null, null, ComponentRef, null, null),
            EnvironmentSelector.Any,
            allowedSlots: [Slot("de")]);

        // When
        var resolution = PlacementResolver.ResolveFor(
            Workload(), Production("de", "se", "sg"), [everywhere, justGermany]);

        // Then
        Assert.AreEqual("just-de", resolution.GoverningRule!.Name.Name);
        Assert.HasCount(1, resolution.SlotNames);
        Assert.AreEqual("de", resolution.SlotNames[0]);
    }

    // Why: this is the property a Deny mode exists for. It has to win by specificity like anything
    // else — a blanket deny that always beat a narrow allow would make the narrow rule unwritable.
    [TestMethod]
    public void ResolveFor_DenyWinsOnlyWhenItIsTheMostSpecificMatch()
    {
        // Given
        var denyEverything = Rule("deny-all", WorkloadSelector.Any, EnvironmentSelector.Any,
            mode: PlacementMode.Deny);

        var allowThisComponent = Rule("allow-mine",
            new WorkloadSelector(null, null, ComponentRef, null, null),
            EnvironmentSelector.Any);

        // When
        var narrowAllowWins = PlacementResolver.ResolveFor(
            Workload(), Production("de"), [denyEverything, allowThisComponent]);

        var denyAlone = PlacementResolver.ResolveFor(
            Workload(), Production("de"), [denyEverything]);

        // Then
        Assert.IsTrue(narrowAllowWins.IsAdmitted);
        Assert.IsFalse(denyAlone.IsAdmitted);
        Assert.IsEmpty(denyAlone.SlotNames);
    }

    // Why: a rule says what is permitted, not what is currently available. A slot with nothing live in
    // it has nowhere to run, so it is counted as unavailable rather than placed into.
    [TestMethod]
    public void ResolveFor_ExcludesSlotsWithNothingLive_ButCountsThem()
    {
        // Given
        var environment = Production("de", "se") with { LiveSlots = new HashSet<string> { "de" } };
        var rule = Rule("everywhere", WorkloadSelector.Any, EnvironmentSelector.Any);

        // When — the workload asks for both slots. What it wants is its own declaration, so the test
        // states it rather than inheriting it from the rule.
        var resolution = PlacementResolver.ResolveFor(Workload(), environment, [rule], ["de", "se"]);

        // Then
        Assert.HasCount(1, resolution.SlotNames);
        Assert.AreEqual("de", resolution.SlotNames[0]);
        Assert.AreEqual(1, resolution.SelectedButUnavailable);
    }

    // Why: a draining slot is being emptied, which needs a different fix from one not built yet — a new
    // spec version rather than waiting — so it is reported apart and not counted as unavailable.
    [TestMethod]
    public void ResolveFor_ReportsDrainingSlotsApart()
    {
        // Given
        var environment = Production("de", "se") with { DrainingSlots = new HashSet<string> { "se" } };
        var rule = Rule("everywhere", WorkloadSelector.Any, EnvironmentSelector.Any);

        // When
        var resolution = PlacementResolver.ResolveFor(Workload(), environment, [rule], ["de", "se"]);

        // Then
        Assert.AreSequenceEqual(["de"], [.. resolution.SlotNames]);
        Assert.AreSequenceEqual(["se"], [.. resolution.DrainingSlots]);
        Assert.AreEqual(0, resolution.SelectedButUnavailable);
    }

    // ── What was asked for, and what the rule allows of it ──

    // Why: a rule with no slot list imposes nothing, which is the ordinary case and the shape of the
    // seeded floor. A rule that quietly narrowed what it admits would be a guardrail nobody wrote.
    [TestMethod]
    public void ResolveFor_WithNoSlotList_GivesTheWorkloadWhatItAsksFor()
    {
        // Given
        var rule = Rule("everywhere", WorkloadSelector.Any, EnvironmentSelector.Any);

        // When
        var resolution = PlacementResolver.ResolveFor(
            Workload(), Production("de", "se", "fr"), [rule], ["de", "se", "fr"]);

        // Then
        Assert.AreSequenceEqual(["de", "se", "fr"], [.. resolution.SlotNames]);
        Assert.IsFalse(resolution.WasClamped);
    }

    // Why: the case a slot list exists for — admitting a workload to production on one slot only. The
    // reduction is reported rather than silent, because running in fewer places than you declared is a
    // fact you are entitled to see, along with the rule that decided it.
    [TestMethod]
    public void ResolveFor_ARuleListingOneSlot_ReducesTheRequestAndSaysSo()
    {
        // Given
        var rule = Rule("prod-de-only", WorkloadSelector.Any, EnvironmentSelector.Any,
            allowedSlots: [Slot("de")]);

        // When
        var resolution = PlacementResolver.ResolveFor(
            Workload(), Production("de", "se", "fr"), [rule], ["de", "se", "fr"]);

        // Then
        Assert.AreSequenceEqual(["de"], [.. resolution.SlotNames]);
        Assert.IsTrue(resolution.WasClamped);
        Assert.AreEqual(2, resolution.ClampedAway);
        Assert.AreEqual("prod-de-only", resolution.GoverningRule!.Name.Name);
    }

    // Why: a slot list narrows the request to what it names, so a platform team can admit a workload to
    // the EU slots only without deciding how many of them it takes.
    [TestMethod]
    public void ARuleListingSeveralSlots_NarrowsTheRequestToThem()
    {
        // Given
        var rule = Rule("eu-only", WorkloadSelector.Any, EnvironmentSelector.Any,
            allowedSlots: [Slot("de"), Slot("se")]);

        // When
        var resolution = PlacementResolver.ResolveFor(
            Workload(), Production("de", "se", "fr"), [rule], ["de", "se", "fr"]);

        // Then
        Assert.AreSequenceEqual(["de", "se"], [.. resolution.SlotNames]);
        Assert.AreEqual(1, resolution.ClampedAway);
    }

    // Why: two versions naming the same slots in a different order must resolve identically, or the
    // same declaration would read as a change every time it was republished.
    [TestMethod]
    public void WantedSlots_ResolveInTheEnvironmentsDeclaredOrder()
    {
        // Given
        var rule = Rule("everywhere", WorkloadSelector.Any, EnvironmentSelector.Any);

        // When
        var resolution = PlacementResolver.ResolveFor(
            Workload(), Production("de", "se", "fr"), [rule], ["fr", "de"]);

        // Then
        Assert.AreSequenceEqual(["de", "fr"], [.. resolution.SlotNames]);
    }

    // Why: a slot the version names and the environment no longer declares is wanted and unreachable.
    // Guessing at another slot would put the workload somewhere its author never wrote; dropping it
    // silently would hide that the version asks for something that no longer exists.
    [TestMethod]
    public void AWantedSlotTheEnvironmentDoesNotDeclare_IsReportedNotGuessed()
    {
        // Given
        var rule = Rule("everywhere", WorkloadSelector.Any, EnvironmentSelector.Any);

        // When
        var resolution = PlacementResolver.ResolveFor(
            Workload(), Production("de", "se"), [rule], ["de", "gone"]);

        // Then
        Assert.AreSequenceEqual(["de"], [.. resolution.SlotNames]);
        Assert.AreSequenceEqual(["gone"], [.. resolution.UndeclaredSlots]);
        Assert.IsFalse(resolution.WasClamped);
    }

    // Why: with nothing asked for, the question is "where could it go", and the honest answer is every
    // declared slot. Picking the first declared one is what made a singleton move when slots were
    // reordered.
    [TestMethod]
    public void ResolveFor_WithNoIntent_ConsidersEveryDeclaredSlot()
    {
        // Given
        var rule = Rule("everywhere", WorkloadSelector.Any, EnvironmentSelector.Any);

        // When
        var resolution = PlacementResolver.ResolveFor(Workload(), Production("de", "se"), [rule]);

        // Then
        Assert.AreSequenceEqual(["de", "se"], [.. resolution.SlotNames]);
        Assert.IsFalse(resolution.WasClamped);
    }

    // Why: silence must not admit. A pair no rule covers is a configuration gap, and treating it as
    // an implicit yes would put work somewhere nobody decided it could go.
    [TestMethod]
    public void ResolveFor_WithNoMatchingRule_ReportsNoGoverningRule()
    {
        // Given
        var stagingOnly = Rule("staging", WorkloadSelector.Any,
            new EnvironmentSelector(null, null, EnvironmentStage.Staging));

        // When
        var resolution = PlacementResolver.ResolveFor(Workload(), Production("de"), [stagingOnly]);

        // Then
        Assert.IsNull(resolution.GoverningRule);
        Assert.IsFalse(resolution.IsAdmitted);
        Assert.IsFalse(resolution.IsPlaceable);
    }

    // Why: most candidates answering "not here" is the ordinary case for a many-environment query,
    // so it must come back as a result rather than an exception.
    [TestMethod]
    public void Resolve_AnswersForEveryCandidate_IncludingOnesNothingAdmits()
    {
        // Given
        var admitted = Production("de");
        var notAdmitted = AnotherProduction("se");

        var rule = Rule("named",
            WorkloadSelector.Any,
            new EnvironmentSelector(admitted.EnvironmentRef, null, null));

        // When
        var resolutions = PlacementResolver.Resolve(Workload(), [admitted, notAdmitted], [rule]);

        // Then
        Assert.HasCount(2, resolutions);
        Assert.IsTrue(resolutions.Single(r => r.Environment == admitted).IsPlaceable);
        Assert.IsFalse(resolutions.Single(r => r.Environment == notAdmitted).IsAdmitted);
    }

    // ── The seeded floor ──

    // Why: a platform with no rule refuses every placement, so a fresh install could not deploy
    // until somebody wrote a rule they had no way to know was required.
    [TestMethod]
    public void SeededDefaultRule_AdmitsAnyWorkloadAnywhere()
    {
        // Given
        var seeded = BuiltInPlacementRules.GetDefaults(OwnerId).Single().Materialize();

        // When
        var resolution = PlacementResolver.ResolveFor(Workload(), Production("de"), [seeded]);

        // Then
        Assert.IsTrue(resolution.IsPlaceable);
    }

    // Why: the floor must be the least specific rule there can be, or a team's own narrower rule
    // would not be able to override it.
    [TestMethod]
    public void SeededDefaultRule_IsAlwaysOutrankedByANarrowerRule()
    {
        // Given
        var seeded = BuiltInPlacementRules.GetDefaults(OwnerId).Single().Materialize();
        var teamRule = Rule("payments-prod",
            new WorkloadSelector(null, SystemRef, null, null, null),
            new EnvironmentSelector(null, null, EnvironmentStage.Production));

        // When
        var applicable = PlacementResolver.RulesFor(Workload(), Production("de"), [seeded, teamRule]);

        // Then
        Assert.AreEqual("payments-prod", applicable[0].Name.Name);
    }
}
