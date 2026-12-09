using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Orchestrator.Application.Tests.Governance;

/// <summary>
/// The third authorization layer, end to end against a real database: author a policy, publish a version,
/// evaluate an intent. These are the tests that would catch the layer silently doing nothing.
/// </summary>
[TestClass]
public class PolicyEvaluatorTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<(Policy Policy, Guid ActorId)> SeedPolicyAsync(
        PolicyEnforcement enforcement,
        IEnumerable<PolicyRule> rules,
        PolicyScope? scope = null,
        PolicyEvaluationPhase phase = PolicyEvaluationPhase.BeforeDeploy,
        string name = "signed-artifacts")
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context, name);
        var policy = TestData.Policy(owner.Id, actor.Id, name, scope: scope);
        policy.PublishNewVersion("1", enforcement, phase, rules, null, null, actor.Id);
        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();
        return (policy, actor.Id);
    }

    private PolicyEvaluator NewEvaluator() =>
        new(new PolicyRepository(_database.NewContext()), NullLogger<PolicyEvaluator>.Instance);

    private static PolicyFacts Facts(params (PolicyFact Fact, string Value)[] values)
    {
        var builder = PolicyFacts.Create();
        foreach (var (fact, value) in values)
            builder.Add(fact, value);
        return builder.Build();
    }

    private static EntityRef Component() => EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());

    [TestMethod]
    public async Task Evaluate_WithEveryRuleSatisfied_Allows()
    {
        await SeedPolicyAsync(PolicyEnforcement.Enforce, [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")]);

        var verdict = await NewEvaluator().EvaluateAsync(
            Component(), PolicyEvaluationPhase.BeforeDeploy, Facts((PolicyFact.ArtifactIsSigned, "true")));

        Assert.IsTrue(verdict.IsAllowed);
        Assert.HasCount(1, verdict.Decisions);
        verdict.EnsureAllowed();
    }

    [TestMethod]
    public async Task Evaluate_WhenEnforcing_AViolationBlocksWithTheAuthoredMessage()
    {
        await SeedPolicyAsync(PolicyEnforcement.Enforce,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true", "Production artifacts must be signed.")]);

        var verdict = await NewEvaluator().EvaluateAsync(
            Component(), PolicyEvaluationPhase.BeforeDeploy, Facts((PolicyFact.ArtifactIsSigned, "false")));

        Assert.IsFalse(verdict.IsAllowed);
        var exception = Assert.ThrowsExactly<ForbiddenException>(verdict.EnsureAllowed);
        Assert.Contains("Production artifacts must be signed.", exception.Message);
        Assert.Contains("was violated", exception.Message);
    }

    // Why: warn mode exists so a rule can be observed before it blocks. If a violation blocked regardless of
    // enforcement there would be no safe way to introduce a guardrail.
    [TestMethod]
    public async Task Evaluate_WhenWarning_RecordsTheFindingWithoutBlocking()
    {
        await SeedPolicyAsync(PolicyEnforcement.Warn, [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")]);

        var verdict = await NewEvaluator().EvaluateAsync(
            Component(), PolicyEvaluationPhase.BeforeDeploy, Facts((PolicyFact.ArtifactIsSigned, "false")));

        Assert.IsTrue(verdict.IsAllowed);
        Assert.HasCount(1, verdict.Warnings);
        verdict.EnsureAllowed();
    }

    // Why: an unevaluated guardrail is not a passed one. This is the difference between a policy layer that
    // protects something and one that looks configured.
    [TestMethod]
    public async Task Evaluate_WithAFactNobodySupplied_BlocksAndSaysItCouldNotBeEvaluated()
    {
        await SeedPolicyAsync(PolicyEnforcement.Enforce, [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")]);

        var verdict = await NewEvaluator().EvaluateAsync(
            Component(), PolicyEvaluationPhase.BeforeDeploy, PolicyFacts.None);

        Assert.IsFalse(verdict.IsAllowed);
        var exception = Assert.ThrowsExactly<ForbiddenException>(verdict.EnsureAllowed);
        // The message distinguishes "could not be evaluated" from "was violated": they call for different
        // fixes, and conflating them sends someone looking for a breach that never happened.
        Assert.Contains("could not be evaluated", exception.Message);
        Assert.Contains("artifact.is-signed", exception.Message);
    }

    [TestMethod]
    public async Task Evaluate_WithNoPoliciesAtAll_IsAllowedAndRecordsNothing()
    {
        var verdict = await NewEvaluator().EvaluateAsync(
            Component(), PolicyEvaluationPhase.BeforeDeploy, PolicyFacts.None);

        Assert.IsTrue(verdict.IsAllowed);
        Assert.IsEmpty(verdict.Decisions);
    }

    // Why: a policy that does not apply must not appear in the verdict at all. Recording an Allowed decision
    // for it would make an audit trail claim it was consulted.
    [TestMethod]
    public async Task Evaluate_ForADifferentPhase_ConsultsNothing()
    {
        await SeedPolicyAsync(PolicyEnforcement.Enforce,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")], phase: PolicyEvaluationPhase.OnRelease);

        var verdict = await NewEvaluator().EvaluateAsync(
            Component(), PolicyEvaluationPhase.BeforeDeploy, Facts((PolicyFact.ArtifactIsSigned, "false")));

        Assert.IsTrue(verdict.IsAllowed);
        Assert.IsEmpty(verdict.Decisions);
    }

    [TestMethod]
    public async Task Evaluate_ForATargetOutsideTheScope_ConsultsNothing()
    {
        await SeedPolicyAsync(PolicyEnforcement.Enforce,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")],
            scope: PolicyScope.ForTypes(CatalogEntityTypes.Resource));

        var verdict = await NewEvaluator().EvaluateAsync(
            Component(), PolicyEvaluationPhase.BeforeDeploy, Facts((PolicyFact.ArtifactIsSigned, "false")));

        Assert.IsTrue(verdict.IsAllowed);
        Assert.IsEmpty(verdict.Decisions);
    }

    // Why: policies compose. One enforcing and one warning must produce one block and one recorded finding —
    // not whichever happened to be evaluated last.
    [TestMethod]
    public async Task Evaluate_WithSeveralApplicablePolicies_ReportsEachIndependently()
    {
        await SeedPolicyAsync(PolicyEnforcement.Enforce,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true", "Must be signed.")], name: "must-sign");
        await SeedPolicyAsync(PolicyEnforcement.Warn,
            [PolicyRule.Equals(PolicyFact.ArtifactHasSbom, "true", "Should have an SBOM.")], name: "want-sbom");

        var verdict = await NewEvaluator().EvaluateAsync(
            Component(),
            PolicyEvaluationPhase.BeforeDeploy,
            Facts((PolicyFact.ArtifactIsSigned, "false"), (PolicyFact.ArtifactHasSbom, "false")));

        Assert.HasCount(2, verdict.Decisions);
        Assert.HasCount(1, verdict.Blocking);
        Assert.HasCount(1, verdict.Warnings);
        Assert.IsFalse(verdict.IsAllowed);
    }

    // Why: suspending a guardrail has to actually stop it gating, or suspension is cosmetic.
    [TestMethod]
    public async Task Evaluate_AfterSuspendingThePolicy_ConsultsNothing()
    {
        // The actor has to be a real user: LastModifiedById is a foreign key, so an invented id is rejected.
        var (policy, actorId) = await SeedPolicyAsync(PolicyEnforcement.Enforce,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")]);
        policy.Suspend("under review", actorId);
        await _database.Context.SaveChangesAsync();

        var verdict = await NewEvaluator().EvaluateAsync(
            Component(), PolicyEvaluationPhase.BeforeDeploy, Facts((PolicyFact.ArtifactIsSigned, "false")));

        Assert.IsTrue(verdict.IsAllowed);
        Assert.IsEmpty(verdict.Decisions);
    }

    // Why: the recorded version id is what lets an audit reconstruct what was enforced after the policy has
    // been edited. Storing only the policy id would let a later edit rewrite history.
    [TestMethod]
    public async Task Evaluate_RecordsTheVersionThatDecided()
    {
        var (policy, _) = await SeedPolicyAsync(PolicyEnforcement.Enforce,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")]);

        var verdict = await NewEvaluator().EvaluateAsync(
            Component(), PolicyEvaluationPhase.BeforeDeploy, Facts((PolicyFact.ArtifactIsSigned, "true")));

        var decision = verdict.Decisions.Single();
        Assert.AreEqual(policy.Id, decision.PolicyId);
        Assert.AreEqual(policy.EffectiveVersion!.Id, decision.PolicyVersionId);
        Assert.AreEqual("1", decision.VersionTag);
        Assert.AreEqual(PolicyEnforcement.Enforce, decision.Enforcement);
    }
}
