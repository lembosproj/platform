using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// What a published version comes to. The resolver is the join this whole model was missing: a
/// declaration that nothing read and a rule that nothing enforced, turned into the set of instances that
/// should exist.
/// </summary>
[TestClass]
public class DeliveryResolverTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();
    private static readonly EntityRef ComponentRef =
        EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());

    private static WorkloadContext Workload() =>
        new(ComponentRef, null, null, EntityRef.To(OrganizationEntityTypes.Group, OwnerId),
            BlueprintType.Component);

    private static EnvironmentCandidate Candidate(
        EnvironmentStage stage,
        params string[] slotNames)
    {
        var slots = slotNames.Select(name => new SlotDefinition(name, null)).ToList();

        return new EnvironmentCandidate(
            EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()),
            EnvironmentType.Dedicated,
            stage,
            slots,
            slotNames.ToHashSet(StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
    }

    private static PlacementRule Allow(string name = "floor", IEnumerable<SlotReference>? allowedSlots = null) =>
        new(QualifiedName.In("lembos", name), OwnerId, WorkloadSelector.Any, EnvironmentSelector.Any,
            PlacementMode.Allow, allowedSlots, 0, null, null);

    /// <summary>An intent entry wanting exactly these slots of one environment.</summary>
    private static PlacementIntentEntry Wants(
        EnvironmentCandidate environment,
        string[] slotNames,
        IEnumerable<InputValue>? overrides = null) =>
        new(environment.EnvironmentRef, slotNames, overrides);

    /// <summary>An intent entry wanting every slot an environment declares — what "every slot" writes.</summary>
    private static PlacementIntentEntry WantsAll(EnvironmentCandidate environment) =>
        Wants(environment, [.. environment.Slots.Select(slot => slot.Name)]);

    private static PlacementRule Deny(string name = "no") =>
        new(QualifiedName.In("lembos", name), OwnerId, WorkloadSelector.Any, EnvironmentSelector.Any,
            PlacementMode.Deny, null, 0, null, null);

    private static InstanceSpecVersion Version(
        PlacementIntent? intent,
        EntityRef? blueprintVersion = null,
        IEnumerable<InputValue>? values = null)
    {
        var spec = new InstanceSpec(
            InstanceSpecType.Component, ComponentRef, OwnerId, null);

        return spec.PublishNewVersion(
            "1.0.0",
            blueprintVersion ?? EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            null, null, values, intent: intent);
    }

    // Why: this is what makes turning the resolver on safe. Every version that exists today declares
    // no intent, and a resolver that treated "admitted" as "wanted" would materialise a workload into
    // every environment a permissive floor allows — which is all of them.
    [TestMethod]
    public void AVersionWithNoIntent_PlansNothing()
    {
        var plan = DeliveryResolver.Resolve(
            Version(null), Workload(), [Candidate(EnvironmentStage.Production, "de")], [Allow()]);

        Assert.IsEmpty(plan.Wanted);
        Assert.IsEmpty(plan.Unbuilt);
        Assert.IsEmpty(plan.Draining);
        Assert.IsEmpty(plan.Refused);
    }

    // Why: admission answers "may this go here", which was never a request to put anything there. An
    // environment the intent does not name is not this version's business, permitted or not.
    [TestMethod]
    public void AnEnvironmentTheIntentDoesNotName_IsNotPlanned()
    {
        var production = Candidate(EnvironmentStage.Production, "de");
        var development = Candidate(EnvironmentStage.Development, "default");

        var intent = PlacementIntent.Of(WantsAll(production));

        var plan = DeliveryResolver.Resolve(
            Version(intent), Workload(), [production, development], [Allow()]);

        Assert.HasCount(1, plan.Wanted);
        Assert.AreEqual(production.EnvironmentRef, plan.Wanted[0].EnvironmentRef);
    }

    // Why: the fan-out nothing did. Naming three slots used to mean "the matrix shows you three cells
    // to create by hand"; it has to mean three instances.
    [TestMethod]
    public void EachNamedSlot_PlansOneInstance()
    {
        var production = Candidate(EnvironmentStage.Production, "de", "se", "fr");

        var intent = PlacementIntent.Of(WantsAll(production));

        var plan = DeliveryResolver.Resolve(
            Version(intent), Workload(), [production], [Allow()]);

        Assert.AreSequenceEqual(
            ["de", "se", "fr"], [.. plan.Wanted.Select(instance => instance.SlotName)]);
    }

    // Why: the row this split exists to produce. Before intent, a refusal was about an environment
    // nobody asked for; now it is a developer's request and a named refusal.
    [TestMethod]
    public void AWantedEnvironmentARuleRefuses_IsReportedWithTheRuleThatRefused()
    {
        var production = Candidate(EnvironmentStage.Production, "de");

        var intent = PlacementIntent.Of(WantsAll(production));

        var plan = DeliveryResolver.Resolve(
            Version(intent), Workload(), [production], [Deny("no-prod-for-you")]);

        Assert.IsEmpty(plan.Wanted);
        Assert.HasCount(1, plan.Refused);
        Assert.AreEqual("lembos/no-prod-for-you", plan.Refused[0].GoverningRuleName);
        Assert.IsFalse(plan.Refused[0].NoRuleMatched);
    }

    // Why: a configuration gap and a decision need different fixes. Both reading as "no" would send
    // somebody to argue with a rule that does not exist.
    [TestMethod]
    public void AWantedEnvironmentNoRuleCovers_IsToldApartFromOneThatWasRefused()
    {
        var production = Candidate(EnvironmentStage.Production, "de");

        var intent = PlacementIntent.Of(WantsAll(production));

        var plan = DeliveryResolver.Resolve(Version(intent), Workload(), [production], []);

        Assert.HasCount(1, plan.Refused);
        Assert.IsTrue(plan.Refused[0].NoRuleMatched);
        Assert.IsNull(plan.Refused[0].GoverningRuleName);
    }

    // Why: a rule's slot list reduces a request rather than refusing it, so the placement stands in
    // fewer places — and the author is entitled to both facts, with the rule that decided.
    [TestMethod]
    public void ARuleListingFewerSlotsReducesThePlanAndIsReported()
    {
        var production = Candidate(EnvironmentStage.Production, "de", "se", "fr");

        var intent = PlacementIntent.Of(WantsAll(production));

        var plan = DeliveryResolver.Resolve(
            Version(intent), Workload(), [production],
            [Allow("prod-de-only", [SlotReference.In(production.EnvironmentRef.Id, "de")])]);

        Assert.HasCount(1, plan.Wanted);
        Assert.HasCount(1, plan.Clamped);
        Assert.AreEqual(2, plan.Clamped[0].ClampedAway);
        Assert.AreEqual("lembos/prod-de-only", plan.Clamped[0].GoverningRuleName);
    }

    // Why: the per-environment values are the point of putting overrides on the intent. A plan that
    // carried the base values everywhere would make the override unobservable at the only moment it
    // matters.
    [TestMethod]
    public void APlannedInstanceCarriesTheValuesForItsOwnEnvironment()
    {
        var production = Candidate(EnvironmentStage.Production, "de");
        var development = Candidate(EnvironmentStage.Development, "default");

        var intent = PlacementIntent.Of(
            WantsAll(development),
            Wants(production, ["de"], [InputValue.Literal("logLevel", "\"warn\"")]));

        var plan = DeliveryResolver.Resolve(
            Version(intent, values: [InputValue.Literal("logLevel", "\"info\"")]),
            Workload(), [production, development], [Allow()]);

        var inProduction = plan.Wanted.Single(i => i.EnvironmentRef == production.EnvironmentRef);
        var inDevelopment = plan.Wanted.Single(i => i.EnvironmentRef == development.EnvironmentRef);

        Assert.AreEqual(new LiteralExpression("\"warn\""), inProduction.Values.Single(v => v.Name == "logLevel").Expression);
        Assert.AreEqual(new LiteralExpression("\"info\""), inDevelopment.Values.Single(v => v.Name == "logLevel").Expression);
    }

    // Why: the spec pins the blueprint version and the blueprint the chart, so every instance a version plans runs the
    // version's blueprint version — none is left for an environment to choose, which would be a second answer to "what
    // runs here" nobody reviewed.
    [TestMethod]
    public void EveryPlannedInstanceRunsTheVersionsBlueprintVersion()
    {
        var production = Candidate(EnvironmentStage.Production, "de");
        var chart = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());

        var plan = DeliveryResolver.Resolve(
            Version(PlacementIntent.Of(WantsAll(production)), blueprintVersion: chart), Workload(), [production], [Allow()]);

        Assert.IsTrue(plan.Wanted.All(instance => instance.BlueprintVersionRef == chart));
    }

    // Why: a slot with nothing live in it has nowhere to run yet. The intent still wants it, so this is
    // not a refusal — it is simply nowhere to go right now, and the resolver must not plan into it. It
    // is named as not built, so a release made meanwhile still goes there once it is.
    [TestMethod]
    public void ASlotWithNothingLive_IsNotPlanned_ButIsNamedAsNotBuilt()
    {
        var production = Candidate(EnvironmentStage.Production, "de", "se") with
        {
            LiveSlots = new HashSet<string> { "de" }
        };

        var intent = PlacementIntent.Of(WantsAll(production));

        var plan = DeliveryResolver.Resolve(Version(intent), Workload(), [production], [Allow()]);

        Assert.AreSequenceEqual(["de"], [.. plan.Wanted.Select(i => i.SlotName)]);
        Assert.AreSequenceEqual(["se"], [.. plan.Unbuilt.Select(i => i.SlotName)]);
        Assert.IsEmpty(plan.Draining);
    }

    // Why: a draining slot is somewhere work is being removed from. Rolling out to it would undo the
    // drain, and dropping it silently would hide that the spec still names it — so it is its own row.
    [TestMethod]
    public void ADrainingSlot_IsReportedAsDraining_NotWanted()
    {
        var production = Draining(Candidate(EnvironmentStage.Production, "de", "se"), "se");
        var intent = PlacementIntent.Of(WantsAll(production));

        var plan = DeliveryResolver.Resolve(Version(intent), Workload(), [production], [Allow()]);

        Assert.AreSequenceEqual(["de"], [.. plan.Wanted.Select(i => i.SlotName)]);
        Assert.AreSequenceEqual(["se"], [.. plan.Draining.Select(d => d.SlotName)]);
    }

    private static EnvironmentCandidate Draining(EnvironmentCandidate candidate, string slotName) =>
        candidate with { DrainingSlots = new HashSet<string>(candidate.DrainingSlots) { slotName } };

    // Why: a slot the version names and the environment has since stopped declaring is wanted and
    // unreachable. It is reported as such rather than silently dropped, and nothing is guessed in its
    // place.
    [TestMethod]
    public void ASlotTheEnvironmentNoLongerDeclares_IsUnresolvable()
    {
        var production = Candidate(EnvironmentStage.Production, "de");

        var intent = PlacementIntent.Of(Wants(production, ["de", "gone"]));

        var plan = DeliveryResolver.Resolve(Version(intent), Workload(), [production], [Allow()]);

        Assert.AreSequenceEqual(["de"], [.. plan.Wanted.Select(i => i.SlotName)]);
        Assert.HasCount(1, plan.Unresolvable);
        Assert.AreEqual("gone", plan.Unresolvable[0].SlotName);
    }
}
