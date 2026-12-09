using Lembos.Core.Governance;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Governance;

/// <summary>
/// Policy holds only what is stable — identity, scope, category, lifecycle. Everything that
/// decides an outcome lives on <see cref="PolicyVersion"/>, so an evaluation recorded against
/// a deployment can be replayed exactly as it ran. The tests below are mostly about that
/// split, and about a policy that decides nothing not silently looking configured.
/// </summary>
[TestClass]
public class PolicyTests
{
    private static QualifiedName Name(string name = "production-release-guard") =>
        QualifiedName.In("lembos", name);

    private static Policy CreatePolicy(
        PolicyScope? scope = null,
        PolicyCategory category = PolicyCategory.ReleaseGuard) =>
        new(
            name: Name(),
            ownerId: Guid.CreateVersion7(),
            category: category,
            scope: scope,
            description: null,
            createdById: null);

    private static PolicyRule ProdStageRule() =>
        PolicyRule.Equals(PolicyFact.EnvironmentStage, "prod");

    // ── Construction ──

    [TestMethod]
    public void Constructor_StartsActiveWithNoEffectiveVersion()
    {
        // Given / When
        var policy = CreatePolicy();

        // Then
        Assert.AreEqual(PolicyStatus.Active, policy.Status);
        Assert.IsNull(policy.EffectiveVersion);
        Assert.IsNotEmpty(policy.DomainEvents!.OfType<PolicyCreatedDomainEvent>());
    }

    // Why: a scope of null means platform-wide, not nothing. Defaulting to "nothing" would
    // make a blanket guardrail — the most common type — silently inert.
    [TestMethod]
    public void Constructor_WithNullScope_GovernsEverything()
    {
        // Given / When
        var policy = CreatePolicy(scope: null);

        // Then
        Assert.IsTrue(policy.Scope.IsUnrestricted);
        Assert.IsTrue(policy.Scope.Covers(EntityRef.To("component", Guid.CreateVersion7())));
    }

    [TestMethod]
    public void Constructor_WithNullName_Throws()
    {
        // Given / When
        var construct = () => new Policy(
            null!, Guid.CreateVersion7(), PolicyCategory.Generic, null, null, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // ── Versions decide outcomes ──

    // Why: this is the split's whole point. A policy with no published version decides
    // nothing, so it must not report an effective version — otherwise a half-configured
    // guardrail would appear live.
    [TestMethod]
    public void EffectiveVersion_WithOnlyADraft_IsNull()
    {
        // Given
        var policy = CreatePolicy();

        // When
        policy.DraftNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [ProdStageRule()], null, null, null);

        // Then
        Assert.IsNull(policy.EffectiveVersion);
    }

    [TestMethod]
    public void PublishNewVersion_BecomesEffectiveAndRaisesEventCarryingTheRules()
    {
        // Given
        var policy = CreatePolicy();
        policy.ClearDomainEvents();

        // When
        var version = policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.OnRelease,
            [ProdStageRule(), PolicyRule.Equals(PolicyFact.InstanceTool, "helm")],
            null, null, Guid.CreateVersion7());

        // Then
        Assert.AreEqual(version, policy.EffectiveVersion);
        var raised = policy.DomainEvents!.OfType<PolicyVersionPublishedDomainEvent>().Single();
        Assert.AreEqual("Enforce", raised.Enforcement);
        Assert.AreEqual("OnRelease", raised.EvaluationPhase);
        Assert.HasCount(2, raised.Rules);
    }

    // Why: a version with neither rules nor an external evaluator would always pass. A
    // guardrail that always passes is worse than no guardrail — it looks like protection.
    [TestMethod]
    public void PublishNewVersion_WithNoRulesAndNoEvaluator_Throws()
    {
        // Given
        var policy = CreatePolicy();

        // When
        var publish = () => policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            rules: null, externalEvaluatorRef: null, description: null, publishedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(publish);
    }

    // Why: the escape hatch. A condition the closed fact vocabulary cannot express goes to an
    // external evaluator rather than forcing PolicyFact to grow a member nothing supplies.
    [TestMethod]
    public void PublishNewVersion_WithExternalEvaluatorAndNoRules_IsAccepted()
    {
        // Given
        var policy = CreatePolicy();

        // When
        var version = policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Audit, PolicyEvaluationPhase.OnPlan,
            rules: null, externalEvaluatorRef: "opa://bundles/cost-controls",
            description: null, publishedByUserId: null);

        // Then
        Assert.AreEqual("opa://bundles/cost-controls", version.ExternalEvaluatorRef);
    }

    // Why: a version that says only how releases queue is a real setting, not an empty guardrail — and it reaches the
    // decision, scoped as narrowly as the policy, which is how the narrowest of several wins (ADR015).
    [TestMethod]
    public void AVersionSayingOnlyHowReleasesQueue_IsAccepted_AndReachesTheDecision()
    {
        // Given
        var component = EntityRef.To("component", Guid.CreateVersion7());
        var policy = CreatePolicy(new PolicyScope(null, [component]));

        // When
        policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.OnRelease,
            rules: null, externalEvaluatorRef: null, description: null, publishedByUserId: null,
            releaseQueue: ReleaseQueueDiscipline.InOrder);
        var decision = policy.Evaluate(component, PolicyEvaluationPhase.OnRelease, PolicyFacts.Create().Build());

        // Then
        Assert.AreEqual(PolicyDecisionOutcome.Allowed, decision?.Outcome);
        Assert.AreEqual(ReleaseQueueDiscipline.InOrder, decision?.ReleaseQueue);
        Assert.AreEqual(2, decision?.ScopeSpecificity);
    }

    // Why: only a promotion asks about a queue; the setting on a on-plan version would look configured and never
    // be read.
    [TestMethod]
    public void AReleaseQueue_OnAVersionNotAskedAtPromotion_IsRefused()
    {
        // Given
        var policy = CreatePolicy();

        // When
        var publish = () => policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.OnPlan,
            rules: [ProdStageRule()], externalEvaluatorRef: null, description: null, publishedByUserId: null,
            releaseQueue: ReleaseQueueDiscipline.InOrder);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(publish);
    }

    // Why: enforcement lives on the version deliberately, so downgrading a guardrail to Warn
    // leaves a version in the history rather than mutating a field. This proves the old
    // enforcement remains readable afterwards.
    [TestMethod]
    public void PublishNewVersion_DowngradingEnforcement_LeavesTheOriginalReadable()
    {
        // Given
        var policy = CreatePolicy();
        var strict = policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [ProdStageRule()], null, null, null);

        // When
        var relaxed = policy.PublishNewVersion(
            "1.1.0", PolicyEnforcement.Warn, PolicyEvaluationPhase.BeforeDeploy,
            [ProdStageRule()], null, "relaxed during migration", null);

        // Then
        Assert.AreEqual(PolicyEnforcement.Enforce, strict.Enforcement);
        Assert.AreEqual(PolicyEnforcement.Warn, relaxed.Enforcement);
        Assert.AreEqual(relaxed, policy.EffectiveVersion);
    }

    // Why: content is frozen at publish, so an operator cannot quietly rewrite the rules a
    // recorded evaluation claims to have passed.
    [TestMethod]
    public void ReplaceRules_OnPublishedVersion_Throws()
    {
        // Given
        var policy = CreatePolicy();
        var version = policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [ProdStageRule()], null, null, null);

        // When
        var rewrite = () => version.ReplaceRules([PolicyRule.Equals(PolicyFact.InstanceTool, "terraform")]);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(rewrite);
    }

    // ── AppliesTo ──

    // Why: both halves have to hold. A policy scoped to environments must not fire on a
    // component, and a policy for BeforeDeploy must not fire at OnRelease.
    [TestMethod]
    public void AppliesTo_RequiresBothScopeAndPhaseToMatch()
    {
        // Given
        var policy = CreatePolicy(scope: PolicyScope.ForTypes("component"));
        policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [ProdStageRule()], null, null, null);

        var component = EntityRef.To("component", Guid.CreateVersion7());
        var environment = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());

        // Then
        Assert.IsTrue(policy.AppliesTo(component, PolicyEvaluationPhase.BeforeDeploy));
        Assert.IsFalse(policy.AppliesTo(component, PolicyEvaluationPhase.OnRelease));
        Assert.IsFalse(policy.AppliesTo(environment, PolicyEvaluationPhase.BeforeDeploy));
    }

    // Why: suspension has to actually stop evaluation. If a suspended policy still applied,
    // the suspend button would be decorative.
    [TestMethod]
    public void AppliesTo_WhenSuspended_IsFalse()
    {
        // Given
        var policy = CreatePolicy();
        policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [ProdStageRule()], null, null, null);
        var component = EntityRef.To("component", Guid.CreateVersion7());

        // When
        policy.Suspend("noisy during incident", null);

        // Then
        Assert.IsFalse(policy.AppliesTo(component, PolicyEvaluationPhase.BeforeDeploy));
        Assert.IsNull(policy.EffectiveVersion);
    }

    // ── Lifecycle ──

    // Why: suspending a guardrail is one of the few Governance changes with a real downstream
    // consequence — dashboards and operators need told while it is true, not afterwards in an
    // audit query. So this event dispatches, unlike most in this Module.
    [TestMethod]
    public void Suspend_RaisesDispatchedEventCarryingTheReason()
    {
        // Given
        var policy = CreatePolicy();
        policy.ClearDomainEvents();

        // When
        policy.Suspend("temporarily relaxed for migration", null);

        // Then
        var raised = policy.DomainEvents!.OfType<PolicySuspendedDomainEvent>().Single();
        Assert.AreEqual("temporarily relaxed for migration", raised.Reason);

    }

    // Why: a suspension with no stated cause tells a future reader nothing about whether it
    // is still needed.
    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void Suspend_WithoutReason_Throws(string reason)
    {
        // Given
        var policy = CreatePolicy();

        // When
        var suspend = () => policy.Suspend(reason, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(suspend);
    }

    [TestMethod]
    public void Resume_ReturnsPolicyToActiveAndRestoresItsEffectiveVersion()
    {
        // Given
        var policy = CreatePolicy();
        var version = policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [ProdStageRule()], null, null, null);
        policy.Suspend("incident", null);

        // When
        policy.Resume(null);

        // Then
        Assert.AreEqual(PolicyStatus.Active, policy.Status);
        Assert.AreEqual(version, policy.EffectiveVersion);
    }

    [TestMethod]
    public void Resume_WhenNotSuspended_Throws()
    {
        // Given
        var policy = CreatePolicy();

        // When
        var resume = () => policy.Resume(null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(resume);
    }

    // Why: archiving retires the guardrail, and no version of a retired policy should still
    // look like a recommended one — otherwise reactivating it later would silently bring back
    // whichever version happened to be published.
    [TestMethod]
    public void Archive_DeprecatesEveryPublishedVersion()
    {
        // Given
        var policy = CreatePolicy();
        var first = policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [ProdStageRule()], null, null, null);
        var second = policy.PublishNewVersion(
            "2.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [PolicyRule.Equals(PolicyFact.InstanceTool, "helm")], null, null, null);

        // When
        policy.Archive("superseded by a platform-wide guard", null);

        // Then
        Assert.AreEqual(VersionStatus.Deprecated, first.Status);
        Assert.AreEqual(VersionStatus.Deprecated, second.Status);
        Assert.IsNull(policy.LatestPublished);
    }

    [TestMethod]
    public void PublishNewVersion_WhenArchived_Throws()
    {
        // Given
        var policy = CreatePolicy();
        policy.Archive("retired", null);

        // When
        var publish = () => policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [ProdStageRule()], null, null, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(publish);
    }

    [TestMethod]
    public void Suspend_WhenArchived_Throws()
    {
        // Given
        var policy = CreatePolicy();
        policy.Archive("retired", null);

        // When
        var suspend = () => policy.Suspend("reason", null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(suspend);
    }

    // ── Seeding ──

    // Why: a seeded policy must arrive with a published version, or startup would produce
    // built-in guardrails that exist and enforce nothing. Materialize does both in one call
    // precisely so a seeder cannot forget.
    [TestMethod]
    public void BuiltInPolicies_MaterializeWithAPublishedVersion()
    {
        // Given
        var ownerId = Guid.CreateVersion7();

        // When
        var seeded = BuiltInPolicies.GetDefaults(ownerId)
            .Select(definition => definition.Materialize())
            .ToList();

        // Then
        Assert.HasCount(4, seeded);

        foreach (var policy in seeded)
        {
            Assert.IsNotNull(policy.EffectiveVersion, $"'{policy.Name}' has no effective version.");
            Assert.IsTrue(
                policy.EffectiveVersion!.Rules.Count > 0 || policy.EffectiveVersion.ApprovalRequirement is not null,
                $"'{policy.Name}' would always pass.");
            Assert.AreEqual(ownerId, policy.OwnerId);
        }
    }

    // Why: the ids are well-known and shared across services, so a refactor that regenerated
    // them would break every reference to a built-in guardrail.
    [TestMethod]
    public void BuiltInPolicies_KeepTheirWellKnownIds()
    {
        // Given / When
        var seeded = BuiltInPolicies.GetDefaults(Guid.CreateVersion7())
            .Select(definition => definition.Materialize())
            .ToList();

        // Then
        Assert.AreSequenceEqual(
        [
            BuiltInPolicies.ProductionReleaseGuardId,
                BuiltInPolicies.ProductionTeardownGuardId,
                BuiltInPolicies.ResourceTeardownGuardId,
                BuiltInPolicies.SignedArtifactGuardId
        ], [.. seeded.Select(policy => policy.Id)], SequenceOrder.InAnyOrder);
    }

    // Why: the signing guard ships in Warn deliberately — a brand-new platform that hard-blocked
    // every unsigned artifact would be unusable on day one, and tightening it should be a
    // deliberate versioned act rather than a default nobody chose.
    [TestMethod]
    public void BuiltInSignedArtifactGuard_ShipsInWarnMode()
    {
        // Given / When
        var guard = BuiltInPolicies.GetDefaults(Guid.CreateVersion7())
            .Single(definition => definition.Id == BuiltInPolicies.SignedArtifactGuardId)
            .Materialize();

        // Then
        Assert.AreEqual(PolicyEnforcement.Warn, guard.EffectiveVersion!.Enforcement);
    }
}
