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
/// A PlacementRule names both sides of a placement — which workloads, which environments — says whether
/// the pair is admitted, and may list the concrete slots an admitted workload may occupy.
/// <para>
/// <b>It admits; it does not place.</b> Which slots a workload occupies is its spec version's intent,
/// written as concrete slots. A rule narrows that at most, and only by listing slots — never by a
/// selector that would admit a slot added later just because it carried the right tag.
/// </para>
/// </summary>
[TestClass]
public class PlacementRuleTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();

    private static EntityRef Component() =>
        EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());

    private static EntityRef System() =>
        EntityRef.To(CatalogEntityTypes.SoftwareSystem, Guid.CreateVersion7());

    private static EntityRef Environment() =>
        EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());

    private static PlacementRule Rule(
        string name = "rule",
        WorkloadSelector? workload = null,
        EnvironmentSelector? environment = null,
        PlacementMode mode = PlacementMode.Allow,
        IEnumerable<SlotReference>? allowedSlots = null,
        int priority = 0) =>
        new(QualifiedName.In("lembos", name), OwnerId,
            workload ?? WorkloadSelector.Any,
            environment ?? EnvironmentSelector.Any,
            mode, allowedSlots, priority, null, null);

    // ── A rule restricts, and only when it means to ──

    // Why: a rule used to have to answer "how many slots", and that was the wrong question to ask it.
    // Which slots a workload wants is its own spec version's declaration; a rule that had to answer made
    // every change to where a workload runs a platform edit against a guardrail. Admitting without
    // restricting is the ordinary case, and it has to be expressible without ceremony.
    [TestMethod]
    public void AnAllowRuleNeedsNoSlotList()
    {
        // Given / When
        var rule = new PlacementRule(
            QualifiedName.In("lembos", "rule"), OwnerId, WorkloadSelector.Any,
            EnvironmentSelector.Any, PlacementMode.Allow, null, 0, null, null);

        // Then
        Assert.IsEmpty(rule.AllowedSlots);
        Assert.IsFalse(rule.RestrictsSlots);
        Assert.IsTrue(rule.Admits);
    }

    // Why: nothing a Deny turns away has slots to restrict, so a slot list on one is a value no reader
    // can act on and every reader has to wonder about.
    [TestMethod]
    public void ADenyRuleWithASlotList_IsRefused()
    {
        // Given / When
        var create = () => new PlacementRule(
            QualifiedName.In("lembos", "no-payments-in-shared"), OwnerId, WorkloadSelector.Any,
            EnvironmentSelector.Any, PlacementMode.Deny,
            [SlotReference.In(Guid.CreateVersion7(), "eu-west")], 0, null, null);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(create);
        Assert.Contains("slots to restrict", error.Message);
    }

    // Why: the same invariant, reached by an edit rather than at creation. A rule that could become a
    // Deny while still listing slots would hold the value the constructor refuses.
    [TestMethod]
    public void MakingARuleWithASlotListADeny_IsRefused()
    {
        // Given
        var rule = Rule(allowedSlots: [SlotReference.In(Guid.CreateVersion7(), "eu-west")]);

        // When
        var deny = () => rule.ChangeMode(PlacementMode.Deny, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(deny);
        Assert.AreEqual(PlacementMode.Allow, rule.Mode);
    }

    // ── Specificity is a total order over both sides ──

    // Why: naming the thing being placed is the more specific claim, so a rule about one component
    // in any production must beat a rule about anything in one named environment. Without the
    // weighting the winner would depend on storage order.
    [TestMethod]
    public void Specificity_WeightsTheWorkloadSideAboveTheEnvironmentSide()
    {
        // Given
        var namedComponentAnywhere = Rule("component-anywhere",
            workload: new WorkloadSelector(null, null, Component(), null, null),
            environment: EnvironmentSelector.Any);

        var anythingInOneEnvironment = Rule("anything-here",
            workload: WorkloadSelector.Any,
            environment: new EnvironmentSelector(Environment(), EnvironmentType.Dedicated,
                EnvironmentStage.Production));

        // Then
        Assert.IsGreaterThan(anythingInOneEnvironment.Specificity, namedComponentAnywhere.Specificity);
    }

    // Why: a strict hierarchy rather than a tally — naming one subject is narrower than any
    // combination of the broader fields, or two genuinely different degrees of narrowness would tie
    // and fall through to priority, which is a tie-break rather than an answer.
    [TestMethod]
    public void Specificity_NamingOneSubject_BeatsEveryBroaderFieldCombined()
    {
        // Given
        var oneSubject = Rule("subject",
            workload: new WorkloadSelector(null, null, Component(), null, null));

        var everythingElse = Rule("broad",
            workload: new WorkloadSelector(
                EntityRef.To(CatalogEntityTypes.BusinessDomain, Guid.CreateVersion7()),
                System(),
                null,
                EntityRef.To("group", OwnerId),
                BlueprintType.Component));

        // Then
        Assert.IsGreaterThan(everythingElse.Specificity, oneSubject.Specificity);
    }

    // Why: the unrestricted pair is the platform-wide default, and a default must be the least
    // specific thing there is or it would outrank the rules meant to override it.
    [TestMethod]
    public void Specificity_OfAnUnrestrictedRule_IsZero()
    {
        // Given / When
        var rule = Rule();

        // Then
        Assert.AreEqual(0, rule.Specificity);
        Assert.IsTrue(rule.WorkloadSelector.IsUnrestricted);
        Assert.IsTrue(rule.EnvironmentSelector.IsUnrestricted);
    }

    // ── Selectors refuse references that cannot mean anything ──

    // Why: an Environment blueprint provisions an environment rather than running in one, so a rule
    // admitting one to an environment describes something that cannot happen.
    [TestMethod]
    public void AWorkloadSelectorNamingEnvironmentBlueprints_IsRefused()
    {
        // Given / When
        var create = () => new WorkloadSelector(null, null, null, null, BlueprintType.Environment);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(create);
        Assert.Contains("not something placed into one", error.Message);
    }

    [TestMethod]
    public void AWorkloadSelectorNamingSomethingUnplaceable_IsRefused()
    {
        // Given / When
        var create = () => new WorkloadSelector(
            null, null, EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()), null, null);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(create);
        Assert.Contains("component or a resource", error.Message);
    }

    // ── Matching ──

    // Why: unset fields are wildcards, which is how a platform-wide default is written. If they
    // matched nothing instead, an empty selector would be unusable rather than universal.
    [TestMethod]
    public void AnUnsetField_IsAWildcard()
    {
        // Given
        var system = System();
        var selector = new WorkloadSelector(null, system, null, null, null);

        // Then — the system must match, everything else is open
        Assert.IsTrue(selector.Matches(null, system, Component(), null, BlueprintType.Component));
        Assert.IsTrue(selector.Matches(null, system, Component(), null, BlueprintType.Resource));
        Assert.IsFalse(selector.Matches(null, System(), Component(), null, BlueprintType.Component));
    }

    [TestMethod]
    public void AnEnvironmentSelector_MatchesOnEveryFieldItSets()
    {
        // Given
        var environment = Environment();
        var selector = new EnvironmentSelector(null, null, EnvironmentStage.Production);

        // Then
        Assert.IsTrue(selector.Matches(environment, EnvironmentType.Dedicated, EnvironmentStage.Production));
        Assert.IsFalse(selector.Matches(environment, EnvironmentType.Dedicated, EnvironmentStage.Staging));
    }

    // ── Allowed slots: concrete, or unrestricted ──

    // Why: a slot name means nothing outside the environment that declares it. A rule allowing
    // prod-a/eu-west must not admit prod-b/eu-west just because the two share a name — that is exactly
    // the leak a bare name would have.
    [TestMethod]
    public void AllowedSlots_PermitOnlyTheListedSlotsOfTheirOwnEnvironment()
    {
        // Given
        var here = Guid.CreateVersion7();
        var elsewhere = Guid.CreateVersion7();
        var rule = Rule(allowedSlots: [SlotReference.In(here, "eu-west")]);

        List<SlotDefinition> declared = [new("eu-west", null), new("eu-north", null)];

        // When
        var inHere = rule.PermittedOf(EntityRef.To(DeliveryEntityTypes.Environment, here), declared);
        var inElsewhere = rule.PermittedOf(EntityRef.To(DeliveryEntityTypes.Environment, elsewhere), declared);

        // Then
        Assert.AreSequenceEqual(["eu-west"], [.. inHere.Select(slot => slot.Name)]);
        Assert.IsEmpty(inElsewhere);
    }

    // Why: an empty list is the ordinary rule and restricts nothing — it is how the seeded floor admits
    // every slot on a platform that has written no rules of its own.
    [TestMethod]
    public void AnEmptySlotList_PermitsEverySlot()
    {
        // Given
        var rule = Rule();
        List<SlotDefinition> declared = [new("eu-west", null), new("eu-north", null)];

        // When
        var permitted = rule.PermittedOf(Environment(), declared);

        // Then
        Assert.HasCount(2, permitted);
    }

    // Why: a slot is named however its author typed it, and "EU-West" must be the same slot as
    // "eu-west" — or a rule would quietly fail to admit the slot its author plainly meant.
    [TestMethod]
    public void ASlotRef_IsNormalisedTheWayASlotNameIs()
    {
        // Given
        var environmentId = Guid.CreateVersion7();

        // Then
        Assert.AreEqual(SlotReference.In(environmentId, "eu-west"), SlotReference.In(environmentId, " EU-West "));
    }

    // ── Status ──

    // Why: a suspended rule must not participate in placement. If it did, suspending one would
    // change nothing about where work may land.
    [TestMethod]
    public void Suspend_MakesTheRuleInactive()
    {
        // Given
        var rule = Rule();

        // When
        rule.Suspend("under review", null);

        // Then
        Assert.IsFalse(rule.IsActive);
        Assert.IsNotEmpty(rule.DomainEvents!.OfType<PlacementRuleSuspendedDomainEvent>());
    }

    [TestMethod]
    public void Resume_ReturnsASuspendedRuleToActive()
    {
        // Given
        var rule = Rule();
        rule.Suspend("under review", null);

        // When
        rule.Resume(null);

        // Then
        Assert.IsTrue(rule.IsActive);
    }

    [TestMethod]
    public void Suspend_OnAnArchivedRule_Throws()
    {
        // Given
        var rule = Rule();
        rule.Archive("replaced", null);

        // When
        var suspend = () => rule.Suspend("under review", null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(suspend);
    }

    // Why: changing where work may land is an auditable act. An edit that raised nothing would make
    // a placement change invisible to anything watching.
    [TestMethod]
    public void ChangingTheSlotsOrMode_AnnouncesTheChange()
    {
        // Given
        var rule = Rule();
        rule.ClearDomainEvents();

        // When
        rule.UpdateAllowedSlots([SlotReference.In(Guid.CreateVersion7(), "eu-west")], null);
        rule.UpdateAllowedSlots([], null);
        rule.ChangeMode(PlacementMode.Deny, null);

        // Then
        Assert.HasCount(3, rule.DomainEvents!.OfType<PlacementRuleChangedDomainEvent>().ToList());
    }

    // Why: an unchanged edit is not a change, and announcing one would have every reconcile look
    // like a placement decision somebody took — including the same slots listed in another order.
    [TestMethod]
    public void ReapplyingTheSameSlots_AnnouncesNothing()
    {
        // Given
        var environmentId = Guid.CreateVersion7();
        var rule = Rule(allowedSlots: [SlotReference.In(environmentId, "a"), SlotReference.In(environmentId, "b")]);
        rule.ClearDomainEvents();

        // When
        rule.UpdateAllowedSlots([SlotReference.In(environmentId, "b"), SlotReference.In(environmentId, "a")], null);

        // Then
        Assert.IsEmpty(rule.DomainEvents!.OfType<PlacementRuleChangedDomainEvent>());
    }
}
