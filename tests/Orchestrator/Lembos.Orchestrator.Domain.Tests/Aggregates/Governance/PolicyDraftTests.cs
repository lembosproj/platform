using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Governance;

/// <summary>
/// A policy version drafted a section at a time, and published only when its readiness withholds nothing (ADR017).
/// </summary>
[TestClass]
public class PolicyDraftTests
{
    private static Policy CreatePolicy() =>
        new(QualifiedName.Default("signed-artifacts"), Guid.CreateVersion7(), PolicyCategory.ReleaseGuard, null, null,
            Guid.CreateVersion7());

    private static readonly PolicyRule Signed = PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true", "Must be signed.");

    private static ReadinessItem Section(Policy policy, PolicyVersion version, string section) =>
        policy.ReadinessOf(version).Sections.Single(item => item.Section == section);

    // Why: a draft exists from its first sheet (ADR017), before its author has decided what it requires — refusing an
    // empty one made "New version" a form that had to be finished in one sitting.
    [TestMethod]
    public void ADraftStartsEmpty_AndAsksForNothingUntilASectionSaysSo()
    {
        // Given
        var policy = CreatePolicy();

        // When
        var draft = policy.DraftNewVersion("1.0.0", copyFromVersionId: null, null, Guid.CreateVersion7());

        // Then
        Assert.AreEqual(ReadinessState.Blocked, Section(policy, draft, PolicySections.Rules).State);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => policy.PublishVersion(draft.Id, null));
    }

    // Why: a new version is nearly always an amendment of the last one, and retyping every rule to change one is how
    // a rule gets dropped by accident.
    [TestMethod]
    public void ADraftFromAnother_CarriesEverythingItDecides_NotItsNotes()
    {
        // Given
        var policy = CreatePolicy();
        var published = policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Warn, PolicyEvaluationPhase.PromotionTime, [Signed], null, "first", null,
            [PolicyRule.Equals(PolicyFact.EnvironmentStage, "prod")], new PolicyApprovalRequirement(2),
            ReleaseQueueDiscipline.InOrder);

        // When
        var draft = policy.DraftNewVersion("1.1.0", published.Id, null, null);

        // Then
        Assert.AreEqual(PolicyEnforcement.Warn, draft.Enforcement);
        Assert.AreEqual(PolicyEvaluationPhase.PromotionTime, draft.EvaluationPhase);
        Assert.AreSequenceEqual(published.Rules.ToList(), [.. draft.Rules]);
        Assert.AreSequenceEqual(published.Conditions.ToList(), [.. draft.Conditions]);
        Assert.AreEqual(published.ApprovalRequirement, draft.ApprovalRequirement);
        Assert.AreEqual(ReleaseQueueDiscipline.InOrder, draft.ReleaseQueue);
        Assert.AreEqual(published.ContentHash, draft.ContentHash);
        Assert.IsNull(draft.Description);
    }

    // Why: each section is its own sheet, and saving one must say so in the trail without touching the others.
    [TestMethod]
    public void ASection_ChangesOnlyItself_AndRaisesAnAmendment()
    {
        // Given
        var policy = CreatePolicy();
        var draft = policy.DraftNewVersion("1.0.0", null, null, null);
        policy.SetDraftRules(draft.Id, [Signed], null);
        policy.ClearDomainEvents();

        // When
        policy.SetDraftApproval(draft.Id, new PolicyApprovalRequirement(1), null);

        // Then
        Assert.HasCount(1, draft.Rules);
        Assert.AreEqual(1, draft.ApprovalRequirement!.Approvers);
        Assert.AreEqual(draft.ContentHash, policy.DomainEvents!.OfType<PolicyVersionAmendedDomainEvent>().Single().ContentHash);
    }

    // Why: a queue is read only when a release arrives. Said where it was set, and refused at publish — not refused
    // while the author is still choosing the phase.
    [TestMethod]
    public void AReleaseQueueOnAVersionNotAskedAtPromotion_IsBlocked()
    {
        // Given
        var policy = CreatePolicy();
        var draft = policy.DraftNewVersion("1.0.0", null, null, null);

        // When
        policy.SetDraftReleaseQueue(draft.Id, ReleaseQueueDiscipline.InOrder, null);

        // Then
        Assert.AreEqual(ReadinessState.Blocked, Section(policy, draft, PolicySections.ReleaseQueue).State);
        policy.SetDraftEnforcement(draft.Id, PolicyEnforcement.Enforce, PolicyEvaluationPhase.PromotionTime, null);
        Assert.AreEqual(ReadinessState.Ready, Section(policy, draft, PolicySections.ReleaseQueue).State);
    }

    // Why: an evaluator is never consulted, so a version delegating to one decides nothing — worth saying, and not a
    // refusal: the field is kept so a stored version still reads.
    [TestMethod]
    public void AnExternalEvaluator_IsACaution()
    {
        // Given
        var policy = CreatePolicy();
        var seed = policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.PreDeploy, [], "opa://lembos/deploy.rego", null, null);

        // When
        var draft = policy.DraftNewVersion("1.1.0", seed.Id, null, null);

        // Then
        Assert.AreEqual(ReadinessState.Caution, Section(policy, draft, PolicySections.Rules).State);
        Assert.IsFalse(policy.ReadinessOf(draft).Withholds);
    }

    [TestMethod]
    public void ADraft_IsRenamedAndDiscarded_AndAPublishedVersionIsNeither()
    {
        // Given
        var policy = CreatePolicy();
        var published = policy.PublishNewVersion("1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.PreDeploy, [Signed], null, null, null);
        var draft = policy.DraftNewVersion("1.1.O", published.Id, null, null);

        // When
        policy.RenameDraftVersion(draft.Id, "1.1.0", null);
        policy.DiscardDraftVersion(draft.Id, null);

        // Then
        Assert.IsNull(policy.FindVersion(draft.Id));
        Assert.AreEqual("1.1.0", policy.DomainEvents!.OfType<PolicyVersionDiscardedDomainEvent>().Single().VersionTag);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => policy.RenameDraftVersion(published.Id, "2.0.0", null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => policy.DiscardDraftVersion(published.Id, null));
    }

    // Why: decommission is asked only of a run that destroys, so a decommission-time version applying when
    // instance.operation is apply would apply to nothing — a guardrail that reads as configured and guards nothing.
    [TestMethod]
    public void AConditionThePhaseNeverMeets_IsBlocked_AndOneItAlwaysMeetsIsNot()
    {
        // Given
        var policy = CreatePolicy();
        var draft = policy.DraftNewVersion("1.0.0", null, null, null);
        policy.SetDraftEnforcement(draft.Id, PolicyEnforcement.Enforce, PolicyEvaluationPhase.DecommissionTime, null);
        policy.SetDraftApproval(draft.Id, new PolicyApprovalRequirement(1), null);

        // When
        policy.SetDraftConditions(draft.Id, [PolicyRule.Equals(PolicyFact.InstanceOperation, "apply")], null);
        var never = Section(policy, draft, PolicySections.Conditions);
        policy.SetDraftConditions(draft.Id, [PolicyRule.Equals(PolicyFact.InstanceOperation, "destroy")], null);
        var always = Section(policy, draft, PolicySections.Conditions);

        // Then
        Assert.AreEqual(ReadinessState.Blocked, never.State);
        Assert.Contains("instance.operation is always destroy", never.Note);
        Assert.AreEqual(ReadinessState.Ready, always.State);
    }

    // Why: the table that says what a phase always supplies is the one the evaluation supplies from; a run is asked
    // at decommission exactly when it destroys.
    [TestMethod]
    public void APhaseAsksExactlyTheRunsItsFixedFactsDescribe()
    {
        Assert.IsTrue(PolicyPhaseFacts.Asks(PolicyEvaluationPhase.DecommissionTime, Core.Delivery.InstanceOperation.Destroy));
        Assert.IsFalse(PolicyPhaseFacts.Asks(PolicyEvaluationPhase.DecommissionTime, Core.Delivery.InstanceOperation.Apply));
        Assert.IsTrue(PolicyPhaseFacts.Asks(PolicyEvaluationPhase.PreDeploy, Core.Delivery.InstanceOperation.Apply));
        Assert.IsTrue(PolicyPhaseFacts.Asks(PolicyEvaluationPhase.PreDeploy, Core.Delivery.InstanceOperation.Destroy));
    }

    // Why: the property this reading exists for — the band and publish give one answer, for each rule.
    [TestMethod]
    public void PublishRefusesExactlyWhenReadinessWithholds()
    {
        var cases = new (string Name, Action<Policy, PolicyVersion> Arrange)[]
        {
            ("asks nothing", (_, _) => { }),
            ("a rule", (policy, draft) => policy.SetDraftRules(draft.Id, [Signed], null)),
            ("approval only", (policy, draft) => policy.SetDraftApproval(draft.Id, new PolicyApprovalRequirement(1), null)),
            ("queue at the wrong phase", (policy, draft) => policy.SetDraftReleaseQueue(draft.Id, ReleaseQueueDiscipline.InOrder, null)),
            ("a condition the phase never meets", (policy, draft) =>
            {
                policy.SetDraftEnforcement(draft.Id, PolicyEnforcement.Enforce, PolicyEvaluationPhase.DecommissionTime, null);
                policy.SetDraftRules(draft.Id, [Signed], null);
                policy.SetDraftConditions(draft.Id, [PolicyRule.Equals(PolicyFact.InstanceOperation, "apply")], null);
            }),
            ("queue at promotion", (policy, draft) =>
            {
                policy.SetDraftEnforcement(draft.Id, PolicyEnforcement.Enforce, PolicyEvaluationPhase.PromotionTime, null);
                policy.SetDraftReleaseQueue(draft.Id, ReleaseQueueDiscipline.InOrder, null);
            })
        };

        foreach (var (name, arrange) in cases)
        {
            // Given
            var policy = CreatePolicy();
            var draft = policy.DraftNewVersion("1.0.0", null, null, null);
            arrange(policy, draft);
            var withholds = policy.ReadinessOf(draft).Withholds;

            // When
            var refused = false;
            try
            {
                policy.PublishVersion(draft.Id, null);
            }
            catch (OrchestratorDomainException)
            {
                refused = true;
            }

            // Then
            Assert.AreEqual(withholds, refused, $"'{name}': readiness and publish disagree.");
        }
    }

    // Why: a presence rule reads a fact the phase does not fix as absent. The check for a rule that never holds read it
    // so, then looked for the fact among the fixed ones and threw, and the version could not be published at all.
    [TestMethod]
    public void APresenceRuleOnAFactThePhaseDoesNotFix_IsPublished()
    {
        // Given
        var policy = CreatePolicy();

        // When
        var version = policy.PublishNewVersion(
            "1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.PromotionTime,
            [new PresenceRule(PolicyFact.ArtifactSourceRepository, true)],
            null, null, Guid.CreateVersion7());

        // Then
        Assert.AreEqual(version.Id, policy.EffectiveVersion?.Id);
    }
}

/// <summary>A rule's value is held to the set its fact is supplied with, where that set is closed.</summary>
[TestClass]
public class PolicyFactValueTests
{
    // Why: a rule naming a stage the platform never supplies was accepted, stored, and never matched anything — a
    // guardrail that read as configured and guarded nothing.
    [TestMethod]
    public void AValueTheFactIsNeverSuppliedWith_IsRefused_NamingTheSet()
    {
        var refused = Assert.ThrowsExactly<OrchestratorDomainException>(
            () => PolicyRule.Equals(PolicyFact.EnvironmentStage, "sandbox"));

        Assert.Contains("dev, test, staging, prod", refused.Message);
    }

    // Why: the value is compared as supplied; a rule written in another case would never match.
    [TestMethod]
    public void AValueInTheSet_IsStoredInTheSpellingItIsSuppliedWith()
    {
        Assert.AreEqual("prod", PolicyRule.Equals(PolicyFact.EnvironmentStage, "PROD").Value);
        Assert.AreEqual("prod", PolicyRule.Equals(PolicyFact.EnvironmentStage, "production").Value);
        Assert.AreSequenceEqual(["apply", "destroy"], [.. PolicyRule.OneOf(PolicyFact.InstanceOperation, ["Apply", " destroy"]).Values]);
    }

    [TestMethod]
    public void APatternAndAnOpenFact_AreNotHeldToASet()
    {
        Assert.AreEqual("pro.*", new PatternRule(PolicyFact.EnvironmentStage, "pro.*").Pattern);
        Assert.AreEqual("github.com/acme/cart", PolicyRule.Equals(PolicyFact.ArtifactSourceRepository, "github.com/acme/cart").Value);
    }

    // Why: the set an editor offers is read from the type that supplies the fact, so the two cannot drift.
    [TestMethod]
    public void TheSetIsWhatTheSuppliersSupply()
    {
        Assert.AreSequenceEqual(["apply", "destroy"], [.. PolicyFact.InstanceOperation.AllowedValues!], SequenceOrder.InAnyOrder);
        CollectionAssert.Contains(PolicyFact.InstanceType.AllowedValues!.ToArray(), PolicyFact.ValueOf(Core.Delivery.InstanceType.Slot));
        Assert.IsNull(PolicyFact.ArtifactSourceRepository.AllowedValues);
    }
}
