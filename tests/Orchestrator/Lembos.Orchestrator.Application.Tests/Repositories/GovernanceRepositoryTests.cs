using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Repositories;

[TestClass]
public class GovernanceRepositoryTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: rules are a converted JSON column and they round-trip through PolicyRule's own constructor. A
    // stored rule that would violate an invariant must fail on read rather than be evaluated as something
    // the domain would never have accepted.
    [TestMethod]
    public async Task PolicyVersion_RoundTripsItsRulesThroughTheDomainConstructor()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var policy = TestData.Policy(owner.Id, actor.Id);
        policy.PublishNewVersion(
            "1",
            PolicyEnforcement.Enforce,
            PolicyEvaluationPhase.BeforeDeploy,
            [
                PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true", "Must be signed."),
                PolicyRule.OneOf(PolicyFact.EnvironmentStage, ["staging", "production"]),
                new PresenceRule(PolicyFact.ArtifactHasSbom, present: true),
                new PatternRule(PolicyFact.ArtifactSourceRepository, "github.com/acme/*")
            ],
            null, null, actor.Id);
        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Policies.Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == policy.Id);
        var version = stored.Versions.Single();

        Assert.AreEqual(PolicyEnforcement.Enforce, version.Enforcement);
        Assert.AreEqual(PolicyEvaluationPhase.BeforeDeploy, version.EvaluationPhase);
        Assert.HasCount(4, version.Rules);

        var signed = (ComparisonRule)version.Rules.Single(rule => rule.Fact == PolicyFact.ArtifactIsSigned);
        Assert.AreEqual(PolicyComparison.Equals, signed.Comparison);
        Assert.AreEqual("true", signed.Value);
        Assert.AreEqual("Must be signed.", signed.Message);

        var stages = (MembershipRule)version.Rules.Single(rule => rule.Fact == PolicyFact.EnvironmentStage);
        Assert.AreEqual(PolicyRuleOperator.In, stages.Operator);
        Assert.AreSequenceEqual(["staging", "prod"], [.. stages.Values]);

        Assert.IsTrue(((PresenceRule)version.Rules.Single(rule => rule.Fact == PolicyFact.ArtifactHasSbom)).Present);
        Assert.AreEqual("github.com/acme/*",
            ((PatternRule)version.Rules.Single(rule => rule.Fact == PolicyFact.ArtifactSourceRepository)).Pattern);
    }

    [TestMethod]
    public async Task Policy_RoundTripsItsScope()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var componentId = Guid.CreateVersion7();
        var scope = new PolicyScope(
            [CatalogEntityTypes.Component],
            [EntityRef.To(CatalogEntityTypes.Component, componentId)]);
        var policy = TestData.Policy(owner.Id, actor.Id, scope: scope);
        policy.PublishNewVersion("1", PolicyEnforcement.Warn, PolicyEvaluationPhase.OnPlan,
            [PolicyRule.Equals(PolicyFact.ComponentLifecycle, "production")], null, null, actor.Id);
        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Policies.SingleAsync(candidate => candidate.Id == policy.Id);

        Assert.AreSequenceEqual([CatalogEntityTypes.Component], [.. stored.Scope.EntityTypes]);
        Assert.AreEqual(componentId, stored.Scope.SpecificEntities.Single().Id);
        Assert.IsFalse(stored.Scope.IsUnrestricted);
    }

    // Why: this is the query the evaluation path runs on every governed command. A suspended policy still
    // exists and is still readable, but it must stop gating — otherwise suspending it is cosmetic.
    [TestMethod]
    public async Task PolicyRepository_GetActiveForPhase_ExcludesSuspendedAndOtherPhases()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);

        var preDeploy = TestData.Policy(owner.Id, actor.Id, "before-deploy");
        preDeploy.PublishNewVersion("1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")], null, null, actor.Id);

        var planTime = TestData.Policy(owner.Id, actor.Id, "on-plan");
        planTime.PublishNewVersion("1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.OnPlan,
            [PolicyRule.Equals(PolicyFact.ComponentLifecycle, "production")], null, null, actor.Id);

        var suspended = TestData.Policy(owner.Id, actor.Id, "suspended");
        suspended.PublishNewVersion("1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [PolicyRule.Equals(PolicyFact.ArtifactHasSbom, "true")], null, null, actor.Id);
        suspended.Suspend("under review", actor.Id);

        _database.Context.Policies.AddRange(preDeploy, planTime, suspended);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new PolicyRepository(reading);
        var active = await repository.GetActiveForPhaseAsync(PolicyEvaluationPhase.BeforeDeploy);

        Assert.HasCount(1, active);
        Assert.AreEqual(preDeploy.Id, active.Single().Id);
    }

    // Why: a draft has no effective version, so it must not be returned as an active guardrail — a rule
    // still under review cannot be allowed to block anything.
    [TestMethod]
    public async Task PolicyRepository_GetActiveForPhase_SkipsAPolicyWhoseOnlyVersionIsADraft()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var policy = TestData.Policy(owner.Id, actor.Id);
        policy.DraftNewVersion("1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")], null, null, actor.Id);
        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new PolicyRepository(reading);

        Assert.IsEmpty(await repository.GetActiveForPhaseAsync(PolicyEvaluationPhase.BeforeDeploy));
    }

    [TestMethod]
    public async Task Policy_DuplicateVersionTag_IsRejectedByTheDatabase()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var policy = TestData.Policy(owner.Id, actor.Id);
        policy.PublishNewVersion("1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")], null, null, actor.Id);
        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();

        await using var second = _database.NewContext();
        second.PolicyVersions.Add(new PolicyVersion(
            policy.Id, "1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [PolicyRule.Equals(PolicyFact.ArtifactHasSbom, "true")], null, null, actor.Id));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    // Why: the audit trail is written by SaveChangesAsync from the domain events every command raises. If
    // that stopped working, changes would commit with no record and nothing else would notice.
    [TestMethod]
    public async Task SaveChanges_WritesAnAuditEntryPerDomainEventWithItsPayload()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var policy = TestData.Policy(owner.Id, actor.Id);
        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var entries = await reading.AuditLog.Where(entry => entry.EntityId == policy.Id).ToListAsync();

        Assert.IsNotEmpty(entries, "creating a policy should leave an audit trail");
        var created = entries.Single(entry => entry.EventName.Contains("created"));
        Assert.AreEqual(actor.Id, created.ActorId);
        Assert.IsNotNull(created.Payload);
        // The payload is the event itself, so the entry records what changed rather than only that it did.
        Assert.Contains(policy.Id.ToString(), created.Payload);
        Assert.IsNotNull(created.PayloadType);
    }
}
