using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Tests.Governance;

/// <summary>
/// Policy evaluated for work at an instance, whatever it builds, from what the server knows about the work (ADR006).
/// </summary>
[TestClass]
public class InstancePolicyCheckTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task SeedPolicyAsync(
        DeliveryScenario scenario,
        PolicyScope scope,
        PolicyEnforcement enforcement,
        PolicyRule rule)
    {
        var policy = TestData.Policy(scenario.OwnerId, scenario.ActorId, "guard", PolicyCategory.ReleaseGuard, scope);
        policy.PublishNewVersion("1", enforcement, PolicyEvaluationPhase.BeforeDeploy, [rule], null, null, scenario.ActorId);

        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();
    }

    /// <summary>What a group's gate and its on-plan policy step record for <paramref name="work"/>.</summary>
    private async Task<List<PolicyEvaluation>> EvaluateAsync(InstanceFacts work)
    {
        await using var reading = _database.NewContext();
        var policy = DeliveryScenario.PolicyCheck(reading);

        return
        [
            .. await policy.EvaluateAtAsync(work, PolicyEvaluationPhase.OnPlan, CancellationToken.None),
            .. await policy.EvaluateAtAsync(work, PolicyEvaluationPhase.BeforeDeploy, CancellationToken.None)
        ];
    }

    private static PolicyRule NoTeardown() =>
        PolicyRule.Equals(PolicyFact.InstanceOperation, "apply", "This may not be torn down.");

    private static InstanceFacts Foundation(DeliveryScenario scenario, InstanceOperation operation = InstanceOperation.Apply) =>
        new(InstanceType.Foundation,
            EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, scenario.SlotInstance.Id),
            EntityRef.To(DeliveryEntityTypes.Environment, scenario.Environment.Id),
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, scenario.EnvironmentVersion.Id),
            scenario.SlotName,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, scenario.BlueprintVersion.Id),
            BlueprintToolType.Terraform,
            ExecutionTargetRef: null,
            ToolContext: null,
            ArtifactRef: null,
            SpecVersionRef: null,
            operation,
            IsRollback: false);

    private static InstanceFacts Resource(DeliveryScenario scenario) =>
        new(InstanceType.Resource,
            EntityRef.To(CatalogEntityTypes.Resource, scenario.Resource.Id),
            EntityRef.To(DeliveryEntityTypes.Environment, scenario.Environment.Id),
            EnvironmentVersionRef: null,
            scenario.SlotName,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, scenario.BlueprintVersion.Id),
            BlueprintToolType.Terraform,
            ExecutionTargetRef: null,
            ToolContext: null,
            ArtifactRef: null,
            SpecVersionRef: null,
            InstanceOperation.Apply,
            IsRollback: false);

    private static InstanceFacts Component(DeliveryScenario scenario) =>
        new(InstanceType.Component,
            EntityRef.To(CatalogEntityTypes.Component, scenario.Component.Id),
            EntityRef.To(DeliveryEntityTypes.Environment, scenario.Environment.Id),
            EnvironmentVersionRef: null,
            scenario.SlotName,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, scenario.BlueprintVersion.Id),
            BlueprintToolType.Helm,
            ExecutionTargetRef: null,
            ToolContext: null,
            EntityRef.To(InfrastructureEntityTypes.Artifact, scenario.Artifact.Id),
            SpecVersionRef: null,
            InstanceOperation.Apply,
            IsRollback: false);

    // Why: a teardown judged like a build would let an enforcing rule against it do nothing. It also shows an
    // environment's level matched against its environment: its subject is an environment instance, which no scope can
    // name.
    [TestMethod]
    public async Task ATeardown_ViolatingAnEnforcingPolicy_IsBlocked()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await SeedPolicyAsync(
            scenario, PolicyScope.ForTypes(DeliveryEntityTypes.Environment), PolicyEnforcement.Enforce, NoTeardown());

        var verdict = (await EvaluateAsync(Foundation(scenario, InstanceOperation.Destroy))).Single();

        Assert.AreEqual(PolicyOutcome.Fail, verdict.Outcome);
        Assert.IsTrue(verdict.IsBlocking);
    }

    // Why: the same rule must not fire on the other direction, or `instance.operation` would not be telling anything apart.
    [TestMethod]
    public async Task ABuild_UnderTheSamePolicy_Passes()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await SeedPolicyAsync(
            scenario, PolicyScope.ForTypes(DeliveryEntityTypes.Environment), PolicyEnforcement.Enforce, NoTeardown());

        var verdict = (await EvaluateAsync(Foundation(scenario))).Single();

        Assert.AreEqual(PolicyOutcome.Pass, verdict.Outcome);
        Assert.IsFalse(verdict.IsBlocking);
    }

    // Why: a warn-mode violation holds the work for a person rather than stopping it.
    [TestMethod]
    public async Task AResource_ViolatingAWarnPolicy_WaitsForApproval()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await SeedPolicyAsync(
            scenario,
            PolicyScope.ForTypes(CatalogEntityTypes.Resource),
            PolicyEnforcement.Warn,
            PolicyRule.Equals(PolicyFact.EnvironmentStage, "dev", "Only provisions in development."));

        var verdict = (await EvaluateAsync(Resource(scenario))).Single();

        Assert.AreEqual(PolicyOutcome.Warn, verdict.Outcome);
        Assert.IsTrue(verdict.RequiresApproval);
        Assert.IsFalse(verdict.IsBlocking);
    }

    // Why: a guardrail that could not be checked is not a passed one. Under Warn it would otherwise only ask for an
    // approval.
    [TestMethod]
    public async Task AnUndecidedPolicy_BlocksEvenInWarnMode()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await SeedPolicyAsync(
            scenario,
            PolicyScope.ForTypes(CatalogEntityTypes.Resource),
            PolicyEnforcement.Warn,
            PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true", "Must be signed."));

        var verdict = (await EvaluateAsync(Resource(scenario))).Single();

        Assert.IsTrue(verdict.Undecided);
        Assert.AreEqual(PolicyEnforcement.Warn, verdict.Enforcement);
        Assert.IsTrue(verdict.IsBlocking);
        StringAssert.Contains(verdict.Message, "artifact.is-signed");
    }

    // ── The seeded guards, as policy (ADR006) ──

    // Why: with the seeded guards, every dev rollout of the sample's cart-service was once held for an approval —
    // "production only" was a rule every dev rollout violated. A dev rollout is nobody's to agree to.
    [TestMethod]
    public async Task ADevRollout_IsNotHeldByTheSeededGuards()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database, stage: EnvironmentStage.Development);
        await scenario.SeedBuiltInPoliciesAsync(_database.Context);

        Assert.IsEmpty(await EvaluateAsync(Component(scenario)));
    }

    // Why: production still waits for one person, and an unsigned build says why in the record — both policies asking
    // for one approver, which one person satisfies.
    [TestMethod]
    public async Task AProductionRollout_OfAnUnsignedBuild_WaitsForOnePerson()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database, stage: EnvironmentStage.Production);
        await scenario.SeedBuiltInPoliciesAsync(_database.Context);

        var verdicts = await EvaluateAsync(Component(scenario));

        Assert.HasCount(2, verdicts);
        Assert.IsTrue(verdicts.All(verdict => verdict is { RequiresApproval: true, RequiredApprovals: 1 }));
    }

    // Why: a rule can tell a chart from a module, and a slot level from a foundation.
    [TestMethod]
    public async Task TheSubjectTypeAndToolAreFacts()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await SeedPolicyAsync(
            scenario, PolicyScope.Everything, PolicyEnforcement.Enforce,
            PolicyRule.Equals(PolicyFact.InstanceTool, "terraform", "Only modules here."));

        var verdict = (await EvaluateAsync(Component(scenario))).Single();

        Assert.IsTrue(verdict.IsBlocking);
        StringAssert.Contains(verdict.Message, "Only modules here.");
    }

    // Why: every declared fact is a promise the work keeps. One declared ahead of its supplier reads as a guardrail and
    // holds all the work it covers as undecided. A fully furnished component's work is the whole vocabulary.
    [TestMethod]
    public async Task WorkAtAnInstance_SuppliesEveryDeclaredFact()
    {
        var scenario = await DeliveryScenario.SeedAsync(
            _database, stage: EnvironmentStage.Development, slotName: "eu-central",
            dimensions: [SlotDimension.Of("country", "DE")]);

        await using var reading = _database.NewContext();
        var facts = await DeliveryScenario.PolicyCheck(reading).GatherFactsAsync(Component(scenario), CancellationToken.None);

        Assert.AreSequenceEqual(
            [.. PolicyFact.GetAll().Select(fact => fact.Field)],
            [.. facts.SuppliedFields],
            SequenceOrder.InAnyOrder);
    }

    // Why: a residency guardrail reads the slot's dimensions. Given the slot's name, "not in Germany" passed a slot
    // declaring country=DE, because its name was not country=DE.
    [TestMethod]
    public async Task TheSlotsDimensionsAreFacts()
    {
        var scenario = await DeliveryScenario.SeedAsync(
            _database, slotName: "eu-central",
            dimensions: [SlotDimension.Of("region", "eu-central-1"), SlotDimension.Of("country", "DE")]);
        await SeedPolicyAsync(
            scenario, PolicyScope.Everything, PolicyEnforcement.Enforce,
            new ComparisonRule(PolicyFact.SlotDimension, PolicyComparison.NotEquals, "country=DE", "Not in Germany."));

        var verdict = (await EvaluateAsync(Component(scenario))).Single();

        Assert.IsTrue(verdict.IsBlocking);
        StringAssert.Contains("Not in Germany.", verdict.Message);
    }
}
