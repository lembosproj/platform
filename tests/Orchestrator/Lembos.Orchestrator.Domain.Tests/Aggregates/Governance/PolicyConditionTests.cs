using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Governance;

/// <summary>
/// A policy version's conditions select which intents it applies to, apart from what it requires of them, and
/// an approval requirement says who must agree — rather than either being written as a rule that every other
/// intent violates (ADR006).
/// </summary>
[TestClass]
public class PolicyConditionTests
{
    private static readonly EntityRef AComponent = EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());

    private static PolicyFacts Facts(string stage, string operation = "apply", bool signed = false) =>
        PolicyFacts.Create()
            .Add(PolicyFact.EnvironmentStage, stage)
            .Add(PolicyFact.InstanceOperation, operation)
            .Add(PolicyFact.ArtifactIsSigned, signed)
            .Build();

    private static Policy Seeded(Guid id) =>
        BuiltInPolicies.GetDefaults(Guid.CreateVersion7()).Single(definition => definition.Id == id).Materialize();

    // Why: the bug. "Production only" written as a rule was violated by every dev rollout, so the seeded
    // signed-artifact guard held every one of them for an approval nobody in dev could give.
    [TestMethod]
    public void AGuardForProductionHasNothingToSayAboutDev()
    {
        foreach (var id in new[]
                 {
                     BuiltInPolicies.ProductionReleaseGuardId,
                     BuiltInPolicies.SignedArtifactGuardId
                 })
        {
            var decision = Seeded(id).Evaluate(AComponent, PolicyEvaluationPhase.BeforeDeploy, Facts("dev"));

            Assert.IsNull(decision, $"{id} decided something about a dev rollout.");
        }
    }

    // Why: production still needs a second person — now as a requirement the run collects, not a fact nobody
    // could have supplied when policy was judged.
    [TestMethod]
    public void TheProductionReleaseGuardAsksForOneApprover()
    {
        var decision = Seeded(BuiltInPolicies.ProductionReleaseGuardId)
            .Evaluate(AComponent, PolicyEvaluationPhase.BeforeDeploy, Facts("prod"));

        Assert.IsNotNull(decision);
        Assert.AreEqual(PolicyDecisionOutcome.Allowed, decision.Outcome);
        Assert.AreEqual(1, decision.Approval?.Approvers);
        Assert.AreEqual(ApproverScope.OwningGroupAndAbove, decision.Approval?.Scope);
    }

    // Why: the release guard covers builds; tearing production down is the teardown guard's, which asks for two.
    [TestMethod]
    public void TearingProductionDownAsksForTwoAndTheReleaseGuardStandsAside()
    {
        var release = Seeded(BuiltInPolicies.ProductionReleaseGuardId)
            .Evaluate(AComponent, PolicyEvaluationPhase.BeforeDeploy, Facts("prod", "destroy"));
        var teardown = Seeded(BuiltInPolicies.ProductionTeardownGuardId)
            .Evaluate(AComponent, PolicyEvaluationPhase.BeforeTeardown, Facts("prod", "destroy"));

        Assert.IsNull(release);
        Assert.AreEqual(2, teardown?.Approval?.Approvers);
    }

    // Why: a warn-mode finding is observed by somebody agreeing to it, so it still asks for one approver.
    [TestMethod]
    public void AnUnsignedProductionArtifactAsksForOnePerson()
    {
        var decision = Seeded(BuiltInPolicies.SignedArtifactGuardId)
            .Evaluate(AComponent, PolicyEvaluationPhase.BeforeDeploy, Facts("prod", signed: false));

        Assert.AreEqual(PolicyDecisionOutcome.Warned, decision?.Outcome);
        Assert.AreEqual(1, decision?.Approval?.Approvers);
    }

    // Why: not knowing whether a guardrail applies is not knowing that it passed.
    [TestMethod]
    public void AConditionNobodyCouldDecideIsUndecided()
    {
        var decision = Seeded(BuiltInPolicies.ProductionReleaseGuardId)
            .Evaluate(AComponent, PolicyEvaluationPhase.BeforeDeploy, PolicyFacts.None);

        Assert.AreEqual(PolicyDecisionOutcome.Undecided, decision?.Outcome);
        Assert.IsTrue(decision!.Blocks);
    }

    // Why: a version may ask only for approvers — but it still has to ask for something before it is published.
    [TestMethod]
    public void AVersionNeedsARuleAnApprovalOrAnEvaluator()
    {
        var empty = new PolicyVersion(
            Guid.CreateVersion7(), "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            rules: [], externalEvaluatorRef: null, description: null, createdById: null,
            conditions: [PolicyRule.Equals(PolicyFact.EnvironmentStage, "prod")]);

        var approvalOnly = new PolicyVersion(
            Guid.CreateVersion7(), "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            rules: [], externalEvaluatorRef: null, description: null, createdById: null,
            approvalRequirement: new PolicyApprovalRequirement(1));

        Assert.IsFalse(empty.AsksForAnything);
        Assert.IsTrue(approvalOnly.AsksForAnything);
    }

    // Why: a requirement that asks for nobody, asks for a committee, or draws on a scope that does not exist is a
    // mistake worth catching where it is written. Stored, a scope nobody stands in could never be met.
    [TestMethod]
    [DataRow(0, ApproverScope.OwningGroupAndAbove)]
    [DataRow(6, ApproverScope.OwningGroupAndAbove)]
    [DataRow(1, (ApproverScope)0)]
    [DataRow(1, (ApproverScope)3)]
    public void AnApprovalRequirementNobodyCouldMeetIsRefused(int approvers, ApproverScope scope) =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new PolicyApprovalRequirement(approvers, scope));

    // Why: who may agree is part of what a version decides. A scope lost when a draft is copied from the version, or
    // when the version judges work, would let people above the owning group agree for a policy that keeps to the group.
    [TestMethod]
    public void AnApprovalRequirementsScope_IsKeptByADraftCopiedFromItsVersion_AndByTheVerdictsItGives()
    {
        // Given
        var policy = new Policy(
            QualifiedName.Default("owners-agree"), Guid.CreateVersion7(), PolicyCategory.ReleaseGuard, null, null,
            Guid.CreateVersion7());
        var published = policy.PublishNewVersion(
            "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy, [], null, null, null,
            approvalRequirement: new PolicyApprovalRequirement(2, ApproverScope.OwningGroup));

        // When
        var draft = policy.DraftNewVersion("1.1.0", published.Id, null, null);
        var verdict = PolicyEvaluation.For(policy, published, PolicyOutcome.Pass, null);

        // Then
        Assert.AreEqual(ApproverScope.OwningGroup, published.ApprovalRequirement!.Scope);
        Assert.AreEqual(ApproverScope.OwningGroup, draft.ApprovalRequirement!.Scope);
        Assert.AreEqual(published.ApprovalRequirement, draft.ApprovalRequirement);
        Assert.AreEqual(2, verdict.RequiredApprovals);
        Assert.AreEqual(ApproverScope.OwningGroup, verdict.ApproverScope);
        Assert.AreEqual(ApproverScope.OwningGroupAndAbove, new PolicyApprovalRequirement(1).Scope);
        Assert.AreNotEqual(new PolicyApprovalRequirement(1), new PolicyApprovalRequirement(1, ApproverScope.OwningGroup));
    }

    // Why: the requirement is said on the policy's summary, and its words feed the version's content hash. A scope
    // left out of them would make two versions that differ in who may agree read and hash the same.
    [TestMethod]
    public void AnApprovalRequirement_SaysHowManyPeople_AndFromWhichGroups()
    {
        Assert.AreEqual(
            "1 approver from the group that owns this work or a group above it", new PolicyApprovalRequirement(1).ToString());
        Assert.AreEqual(
            "2 approvers from the group that owns this work",
            new PolicyApprovalRequirement(2, ApproverScope.OwningGroup).ToString());
    }

    // Why: the scope decides who may agree. Admitting somebody above the owning group for a policy that keeps to the
    // group, or anybody outside the work's groups at all, would let people agree to work that is not theirs to judge.
    [TestMethod]
    public void TheOwningGroupScope_AdmitsOnlyTheOwningGroup_TheDefaultAlsoAGroupAbove_AndNeitherSomebodyOutside()
    {
        Assert.IsTrue(ApproverScope.OwningGroup.Admits(OwnerStanding.OwningGroup));
        Assert.IsFalse(ApproverScope.OwningGroup.Admits(OwnerStanding.GroupAbove));
        Assert.IsFalse(ApproverScope.OwningGroup.Admits(OwnerStanding.Outside));

        Assert.IsTrue(ApproverScope.OwningGroupAndAbove.Admits(OwnerStanding.OwningGroup));
        Assert.IsTrue(ApproverScope.OwningGroupAndAbove.Admits(OwnerStanding.GroupAbove));
        Assert.IsFalse(ApproverScope.OwningGroupAndAbove.Admits(OwnerStanding.Outside));
    }

    // Why: conditions and approvals change what a version decides, so they change its content hash — two
    // versions differing only in who must agree are different versions.
    [TestMethod]
    public void ConditionsAndApprovalsAreInTheContentHash()
    {
        PolicyVersion Version(int approvers, string stage, ApproverScope scope = ApproverScope.OwningGroupAndAbove) => new(
            Guid.CreateVersion7(), "1.0.0", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            rules: [], externalEvaluatorRef: null, description: null, createdById: null,
            conditions: [PolicyRule.Equals(PolicyFact.EnvironmentStage, stage)],
            approvalRequirement: new PolicyApprovalRequirement(approvers, scope));

        Assert.AreNotEqual(Version(1, "prod").ContentHash, Version(2, "prod").ContentHash);
        Assert.AreNotEqual(Version(1, "prod").ContentHash, Version(1, "staging").ContentHash);
        Assert.AreNotEqual(Version(1, "prod").ContentHash, Version(1, "prod", ApproverScope.OwningGroup).ContentHash);
    }
}
