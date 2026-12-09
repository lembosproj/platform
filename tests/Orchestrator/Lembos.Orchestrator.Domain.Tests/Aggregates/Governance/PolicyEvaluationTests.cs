using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Governance;

/// <summary>
/// The evaluation engine is where a policy stops being a record and starts being a guardrail, so these
/// tests care most about the three ways a guardrail fails quietly: passing a rule it never checked,
/// comparing numbers as strings, and reporting Allowed for a version that delegates elsewhere.
/// </summary>
[TestClass]
public class PolicyEvaluationTests
{
    private static PolicyFacts Facts(params (PolicyFact Fact, string? Value)[] values)
    {
        var builder = PolicyFacts.Create();
        foreach (var (fact, value) in values)
            builder.Add(fact, value);
        return builder.Build();
    }

    // ── Rule level ──

    [TestMethod]
    public void Equals_MatchesCaseInsensitively()
    {
        var rule = PolicyRule.Equals(PolicyFact.EnvironmentStage, "PROD");

        Assert.AreEqual(PolicyRuleOutcome.Satisfied, rule.Evaluate(Facts((PolicyFact.EnvironmentStage, "Prod"))));
        Assert.AreEqual(PolicyRuleOutcome.Violated, rule.Evaluate(Facts((PolicyFact.EnvironmentStage, "staging"))));
    }

    // Why: a fact that was never supplied has not been checked. Reporting it Satisfied is how a guardrail
    // ends up looking configured while enforcing nothing.
    [TestMethod]
    public void AnyOperator_WithAMissingFact_IsIndeterminateRatherThanPassing()
    {
        var rule = PolicyRule.Equals(PolicyFact.EnvironmentStage, "production");

        Assert.AreEqual(PolicyRuleOutcome.Indeterminate, rule.Evaluate(PolicyFacts.None));
    }

    // Why: presence operators are exactly the ones a missing fact answers, so they must stay decidable.
    [TestMethod]
    public void PresenceOperators_AreDecidableWithoutTheFact()
    {
        var exists = new PresenceRule(PolicyFact.ArtifactSourceRepository, true);
        var notExists = new PresenceRule(PolicyFact.ArtifactSourceRepository, false);

        Assert.AreEqual(PolicyRuleOutcome.Violated, exists.Evaluate(PolicyFacts.None));
        Assert.AreEqual(PolicyRuleOutcome.Satisfied, notExists.Evaluate(PolicyFacts.None));

        var supplied = Facts((PolicyFact.ArtifactSourceRepository, "github.com/lembos/checkout"));
        Assert.AreEqual(PolicyRuleOutcome.Satisfied, exists.Evaluate(supplied));
        Assert.AreEqual(PolicyRuleOutcome.Violated, notExists.Evaluate(supplied));
    }

    // Why: an empty string is a supplied value, not an absent one — Exists must answer false for it rather
    // than becoming indeterminate.
    [TestMethod]
    public void Exists_TreatsAnEmptyValueAsAbsentButStillDecidable()
    {
        var exists = new PresenceRule(PolicyFact.ArtifactSourceRepository, true);

        Assert.AreEqual(PolicyRuleOutcome.Violated, exists.Evaluate(Facts((PolicyFact.ArtifactSourceRepository, ""))));
    }

    [TestMethod]
    public void In_MatchesAnyMemberOfTheSet()
    {
        var rule = PolicyRule.OneOf(PolicyFact.EnvironmentStage, ["staging", "prod"]);

        Assert.AreEqual(PolicyRuleOutcome.Satisfied, rule.Evaluate(Facts((PolicyFact.EnvironmentStage, "prod"))));
        Assert.AreEqual(PolicyRuleOutcome.Violated, rule.Evaluate(Facts((PolicyFact.EnvironmentStage, "dev"))));
    }

    [TestMethod]
    public void NotIn_IsTheComplementOfIn()
    {
        var rule = new MembershipRule(PolicyFact.EnvironmentStage, ["dev", "test"], excluded: true);

        Assert.AreEqual(PolicyRuleOutcome.Satisfied, rule.Evaluate(Facts((PolicyFact.EnvironmentStage, "prod"))));
        Assert.AreEqual(PolicyRuleOutcome.Violated, rule.Evaluate(Facts((PolicyFact.EnvironmentStage, "test"))));
    }

    [TestMethod]
    public void BooleanFacts_CompareRegardlessOfCasing()
    {
        var mustBeSigned = PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true");

        Assert.AreEqual(PolicyRuleOutcome.Satisfied, mustBeSigned.Evaluate(Facts((PolicyFact.ArtifactIsSigned, "True"))));
        Assert.AreEqual(PolicyRuleOutcome.Violated, mustBeSigned.Evaluate(Facts((PolicyFact.ArtifactIsSigned, "false"))));
    }

    // Why: rule values are author-supplied and stored, so an arbitrary regex in the evaluation path of every
    // governed request would be a denial-of-service vector. Matching is glob-style on purpose.
    [TestMethod]
    public void Matches_IsGlobStyleAndTreatsRegexMetacharactersLiterally()
    {
        var rule = new PatternRule(PolicyFact.ArtifactSourceRepository, "github.com/lembos/*");

        Assert.AreEqual(PolicyRuleOutcome.Satisfied,
            rule.Evaluate(Facts((PolicyFact.ArtifactSourceRepository, "github.com/lembos/checkout"))));
        // The '.' is escaped, so it does not match an arbitrary character.
        Assert.AreEqual(PolicyRuleOutcome.Violated,
            rule.Evaluate(Facts((PolicyFact.ArtifactSourceRepository, "githubXcom/lembos/checkout"))));
        Assert.AreEqual(PolicyRuleOutcome.Violated,
            rule.Evaluate(Facts((PolicyFact.ArtifactSourceRepository, "gitlab.com/other/thing"))));
    }

    [TestMethod]
    public void Explain_PrefersTheAuthoredMessage()
    {
        var withMessage = PolicyRule.Equals(
            PolicyFact.ArtifactIsSigned, "true", "Production artifacts must be signed.");
        var withoutMessage = PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true");

        Assert.AreEqual("Production artifacts must be signed.", withMessage.Explain());
        Assert.Contains("artifact.is-signed", withoutMessage.Explain());
    }

    // ── Version level ──

    private static PolicyVersion Version(
        PolicyEnforcement enforcement,
        IEnumerable<PolicyRule>? rules,
        string? externalEvaluator = null) =>
        new(Guid.CreateVersion7(), "1", enforcement, PolicyEvaluationPhase.BeforeDeploy,
            rules, externalEvaluator, null, Guid.CreateVersion7());

    [TestMethod]
    public void EvaluateRules_WithEveryRuleSatisfied_IsAllowed()
    {
        var version = Version(PolicyEnforcement.Enforce, [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")]);

        var outcome = version.EvaluateRules(Facts((PolicyFact.ArtifactIsSigned, "true")), out var findings);

        Assert.AreEqual(PolicyDecisionOutcome.Allowed, outcome);
        Assert.IsEmpty(findings);
    }

    [TestMethod]
    public void EvaluateRules_WhenEnforcing_AViolationDenies()
    {
        var version = Version(PolicyEnforcement.Enforce,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true", "Must be signed.")]);

        var outcome = version.EvaluateRules(Facts((PolicyFact.ArtifactIsSigned, "false")), out var findings);

        Assert.AreEqual(PolicyDecisionOutcome.Denied, outcome);
        Assert.AreEqual("Must be signed.", findings.Single());
    }

    // Why: warn mode exists so a rule can be observed in production before it starts blocking. If a
    // violation denied regardless of enforcement, there would be no safe way to introduce a guardrail.
    [TestMethod]
    public void EvaluateRules_WhenWarningOrAuditing_AViolationOnlyWarns()
    {
        foreach (var enforcement in new[] { PolicyEnforcement.Warn, PolicyEnforcement.Audit })
        {
            var version = Version(enforcement, [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")]);

            var outcome = version.EvaluateRules(Facts((PolicyFact.ArtifactIsSigned, "false")), out var findings);

            Assert.AreEqual(PolicyDecisionOutcome.Warned, outcome, $"enforcement {enforcement}");
            Assert.HasCount(1, findings);
        }
    }

    // Why: Audit records a finding and gates nothing. Asking for an approver on an audit-mode violation turned Audit
    // into Warn, and held work for a person the policy never asked for.
    [TestMethod]
    public void AnAuditViolation_AsksForNoApprover_WhileAWarnViolationAsksForOne()
    {
        // Given
        var audit = Version(PolicyEnforcement.Audit, [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")]);
        var warn = Version(PolicyEnforcement.Warn, [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")]);

        // When / Then
        Assert.IsNull(audit.ApprovalFor(PolicyDecisionOutcome.Warned));
        Assert.AreEqual(1, warn.ApprovalFor(PolicyDecisionOutcome.Warned)!.Approvers);
    }

    // Why: a policy is a conjunction. Reporting Allowed while one condition went unchecked is a false
    // assurance, so one indeterminate rule outweighs every rule that passed.
    [TestMethod]
    public void EvaluateRules_WithOneUncheckableRule_IsUndecidedEvenIfTheRestPass()
    {
        var version = Version(PolicyEnforcement.Enforce,
        [
            PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true"),
            PolicyRule.Equals(PolicyFact.EnvironmentStage, "production")
        ]);

        var outcome = version.EvaluateRules(Facts((PolicyFact.ArtifactIsSigned, "true")), out var findings);

        Assert.AreEqual(PolicyDecisionOutcome.Undecided, outcome);
        Assert.Contains("environment.stage", findings.Single());
    }

    // Why: this method cannot reach OPA or CEL. Returning Allowed would turn an unreachable evaluator into
    // a disabled guardrail.
    [TestMethod]
    public void EvaluateRules_WithAnExternalEvaluator_IsUndecidedRatherThanAllowed()
    {
        var version = Version(PolicyEnforcement.Enforce, null, "opa://lembos/deploy.rego");

        var outcome = version.EvaluateRules(PolicyFacts.None, out var findings);

        Assert.AreEqual(PolicyDecisionOutcome.Undecided, outcome);
        Assert.Contains("opa://lembos/deploy.rego", findings.Single());
    }

    // Why: a version asking for nothing would always pass. A draft may be that while it is written (ADR017); it is
    // published at once only by a caller holding the whole version, and that path is refused it.
    [TestMethod]
    public void Version_AskingForNothing_IsNeverPublished()
    {
        var policy = new Policy(
            QualifiedName.Default("empty"), Guid.CreateVersion7(), PolicyCategory.ReleaseGuard, null, null, Guid.CreateVersion7());

        Assert.ThrowsExactly<Exceptions.OrchestratorDomainException>(() => policy.PublishNewVersion(
            "1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy, [], null, null, Guid.CreateVersion7()));
    }

    // ── Policy level ──

    private static Policy ActivePolicy(PolicyScope? scope = null)
    {
        var policy = new Policy(
            QualifiedName.Default("signed-artifacts"), Guid.CreateVersion7(),
            PolicyCategory.ReleaseGuard, scope, null, Guid.CreateVersion7());
        policy.PublishNewVersion(
            "1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true", "Must be signed.")],
            null, null, Guid.CreateVersion7());
        return policy;
    }

    [TestMethod]
    public void Evaluate_ReturnsADecisionCarryingTheVersionThatWasEnforced()
    {
        var policy = ActivePolicy();
        var target = EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());

        var decision = policy.Evaluate(target, PolicyEvaluationPhase.BeforeDeploy, Facts((PolicyFact.ArtifactIsSigned, "false")));

        Assert.IsNotNull(decision);
        Assert.AreEqual(policy.Id, decision.PolicyId);
        // The version id is what lets an audit reconstruct what was enforced after the policy is edited.
        Assert.AreEqual(policy.EffectiveVersion!.Id, decision.PolicyVersionId);
        Assert.AreEqual(PolicyDecisionOutcome.Denied, decision.Outcome);
        Assert.IsTrue(decision.Blocks);
    }

    // Why: a policy that does not apply has nothing to say. Manufacturing an Allowed decision would make
    // an audit trail claim it was consulted.
    [TestMethod]
    public void Evaluate_ForTheWrongPhase_ReturnsNullRatherThanAllowed()
    {
        var policy = ActivePolicy();
        var target = EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());

        Assert.IsNull(policy.Evaluate(target, PolicyEvaluationPhase.OnPlan, PolicyFacts.None));
    }

    [TestMethod]
    public void Evaluate_ForATargetOutsideTheScope_ReturnsNull()
    {
        var policy = ActivePolicy(PolicyScope.ForTypes(CatalogEntityTypes.Resource));
        var component = EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());

        Assert.IsNull(policy.Evaluate(component, PolicyEvaluationPhase.BeforeDeploy, PolicyFacts.None));
    }

    [TestMethod]
    public void Evaluate_WhenSuspended_ReturnsNull()
    {
        var policy = ActivePolicy();
        policy.Suspend("under review", Guid.CreateVersion7());
        var target = EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());

        Assert.IsNull(policy.Evaluate(target, PolicyEvaluationPhase.BeforeDeploy, PolicyFacts.None));
    }

    // Why: two contributors disagreeing about one fact is a caller bug. Last-writer-wins would let
    // registration order decide a guardrail.
    [TestMethod]
    public void PolicyFacts_RejectsTheSameFactTwice()
    {
        var builder = PolicyFacts.Create().Add(PolicyFact.EnvironmentStage, "production");

        Assert.ThrowsExactly<Exceptions.OrchestratorDomainException>(
            () => builder.Add(PolicyFact.EnvironmentStage, "staging"));
    }
}
