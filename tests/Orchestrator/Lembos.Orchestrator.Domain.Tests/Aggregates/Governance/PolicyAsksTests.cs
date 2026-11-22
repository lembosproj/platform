using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Governance;

/// <summary>
/// What a policy asks of an intent judged before every fact it reads is known: a version's path, read before a release
/// carries the build its rules may read (ADR006, ADR015). The rules on a later fact are checks made once it is known;
/// everything else is decided as the release's own evaluation decides it.
/// </summary>
[TestClass]
public class PolicyAsksTests
{
    private static readonly EntityRef AComponent = EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());

    private static readonly IReadOnlySet<string> TheBuild = new HashSet<string>(
        [PolicyFact.ArtifactIsSigned.Field, PolicyFact.ArtifactSourceRepository.Field], StringComparer.Ordinal);

    private static readonly PolicyFacts InProduction = PolicyFacts.Create()
        .Add(PolicyFact.EnvironmentStage, "production")
        .Add(PolicyFact.InstanceOperation, "apply")
        .Build();

    private static Policy Promotion(
        PolicyEnforcement enforcement,
        IEnumerable<PolicyRule>? rules = null,
        IEnumerable<PolicyRule>? conditions = null,
        PolicyApprovalRequirement? approval = null)
    {
        var policy = new Policy(
            QualifiedName.Default("into-production"), Guid.CreateVersion7(),
            PolicyCategory.ReleaseGuard, null, null, Guid.CreateVersion7());
        policy.PublishNewVersion(
            "1", enforcement, PolicyEvaluationPhase.PromotionTime, rules, null, null, Guid.CreateVersion7(),
            conditions, approval);
        return policy;
    }

    // Why: the path is read before any build exists. A rule on the build read there as undecided would say every
    // gate refuses every release, which the gate never does once a release brings its build.
    [TestMethod]
    public void ARuleOnTheBuild_IsACheck_NotUndecided()
    {
        // Given
        var policy = Promotion(PolicyEnforcement.Warn, [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")]);

        // When
        var asks = policy.AsksOf(AComponent, PolicyEvaluationPhase.PromotionTime, InProduction, TheBuild);

        // Then
        Assert.IsNotNull(asks);
        Assert.AreEqual(PolicyDecisionOutcome.Allowed, asks.Decision.Outcome);
        Assert.AreEqual(PolicyFact.ArtifactIsSigned, asks.Checks.Single().Fact);
        Assert.AreEqual(1, asks.IfCheckFails?.Approvers, "A warn-mode finding asks one person, as the release's own evaluation does.");
    }

    // Why: what a failing check is answered with is the version's, so the path never promises less than the gate asks.
    [TestMethod]
    public void AFailingCheck_IsRefusedWhereThePolicyEnforces_AndAsksWhoItNamesWhereItWarns()
    {
        // Given
        var signed = PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true");
        var enforced = Promotion(PolicyEnforcement.Enforce, [signed]);
        var warned = Promotion(PolicyEnforcement.Warn, [signed], approval: new PolicyApprovalRequirement(2, ApproverScope.OwningGroup));

        // When
        var refused = enforced.AsksOf(AComponent, PolicyEvaluationPhase.PromotionTime, InProduction, TheBuild);
        var asked = warned.AsksOf(AComponent, PolicyEvaluationPhase.PromotionTime, InProduction, TheBuild);

        // Then
        Assert.IsNull(refused?.IfCheckFails);
        Assert.AreEqual(2, asked?.IfCheckFails?.Approvers);
        Assert.AreEqual(ApproverScope.OwningGroup, asked?.IfCheckFails?.Scope);
        Assert.AreEqual(2, asked?.Decision.Approval?.Approvers, "A build that passes is still asked for who the version names.");
    }

    // Why: a policy applying only to some builds is said with what it applies under, not dropped and not undecided.
    [TestMethod]
    public void AConditionOnTheBuild_IsWhatItAppliesUnder()
    {
        // Given
        var policy = Promotion(
            PolicyEnforcement.Enforce,
            conditions: [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "false")],
            approval: new PolicyApprovalRequirement(1));

        // When
        var asks = policy.AsksOf(AComponent, PolicyEvaluationPhase.PromotionTime, InProduction, TheBuild);

        // Then
        Assert.IsNotNull(asks);
        Assert.AreEqual(PolicyFact.ArtifactIsSigned, asks.Conditions.Single().Fact);
        Assert.AreEqual(1, asks.Decision.Approval?.Approvers);
    }

    // Why: "no source repository" read before the build is a fact still to come, not a build without one. Read as
    // absent, a presence rule would say every release is refused, or passed, before any build exists.
    [TestMethod]
    public void APresenceRuleOnTheBuild_WaitsForIt()
    {
        // Given
        var policy = Promotion(
            PolicyEnforcement.Enforce, [new PresenceRule(PolicyFact.ArtifactSourceRepository, true)]);

        // When
        var asks = policy.AsksOf(AComponent, PolicyEvaluationPhase.PromotionTime, InProduction, TheBuild);

        // Then
        Assert.AreEqual(PolicyDecisionOutcome.Allowed, asks?.Decision.Outcome);
        Assert.HasCount(1, asks!.Checks);
    }

    // Why: a rule on a fact that never comes at the gate is decided as the gate decides it — undecided, which blocks.
    [TestMethod]
    public void ARuleOnAFactNoReleaseBrings_IsUndecided()
    {
        // Given
        var policy = Promotion(PolicyEnforcement.Enforce, [PolicyRule.Equals(PolicyFact.InstanceTool, "Helm")]);

        // When
        var asks = policy.AsksOf(AComponent, PolicyEvaluationPhase.PromotionTime, InProduction, TheBuild);

        // Then
        Assert.AreEqual(PolicyDecisionOutcome.Undecided, asks?.Decision.Outcome);
        Assert.IsEmpty(asks!.Checks);
    }

    // Why: with nothing to come, the reading is the evaluation itself — one definition for the path and the gate.
    [TestMethod]
    public void WithNothingLater_ItsDecisionIsTheEvaluation()
    {
        // Given
        var policy = Promotion(PolicyEnforcement.Enforce, [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")]);

        // When
        var asks = policy.AsksOf(AComponent, PolicyEvaluationPhase.PromotionTime, InProduction, PolicyVersion.NoFactsLater);
        var decision = policy.Evaluate(AComponent, PolicyEvaluationPhase.PromotionTime, InProduction);

        // Then
        Assert.AreEqual(decision?.Outcome, asks?.Decision.Outcome);
        CollectionAssert.AreEqual(decision?.Findings.ToList(), asks?.Decision.Findings.ToList());
        Assert.AreEqual(PolicyDecisionOutcome.Undecided, decision?.Outcome);
        Assert.IsEmpty(asks!.Checks);
    }
}
