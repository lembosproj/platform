using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Organization;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// What a version's path says each entry gate asks, before any release is made (ADR015): the gate's own promotion-time
/// evaluation, with the build a release brings left as a check, and the freeze and the suspension a release waits on.
/// </summary>
[TestClass]
public class SpecEntryGateTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private static GetInstanceSpecEntryGatesQueryHandler Reader(OrchestratorDbContext context) =>
        new(new InstanceSpecRepository(context),
            new EnvironmentRepository(context),
            new ComponentRepository(context),
            new ResourceRepository(context),
            new GroupRepository(context),
            DeliveryScenario.PromotionPolicy(context));

    /// <summary>The scenario, with a published spec version placing the component in its production environment.</summary>
    private async Task<(DeliveryScenario Scenario, InstanceSpec Spec)> SeedAsync()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        var spec = new InstanceSpec(InstanceSpecType.Component, scenario.Component.ToRef(), scenario.OwnerId, scenario.ActorId);
        spec.PublishNewVersion(
            "1.0.0", scenario.BlueprintVersionRef(), null, scenario.ActorId,
            intent: PlacementIntent.Of(new PlacementIntentEntry(scenario.Environment.ToRef(), [scenario.SlotName])));

        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        return (scenario, spec);
    }

    private async Task<EntryGateDto> GateAsync(InstanceSpec spec, DeliveryEnvironment environment)
    {
        await using var reading = _database.NewContext();
        var gates = await Reader(reading).Handle(new GetInstanceSpecEntryGatesQuery(spec.Id), CancellationToken.None);

        return gates.Single(gate => gate.EnvironmentId == environment.Id);
    }

    // Why: a gate that asks nothing must read as inert. One marked for nothing would teach readers to ignore the marks.
    [TestMethod]
    public async Task WhereNothingGates_TheGateAsksNothing()
    {
        // Given
        var (scenario, spec) = await SeedAsync();

        // When
        var gate = await GateAsync(spec, scenario.Environment);

        // Then
        Assert.IsFalse(gate.AsksAnything);
        Assert.IsFalse(gate.Holds);
        Assert.IsEmpty(gate.Policies);
    }

    // Why: the reason for the row. Who has to agree is said with the group they come from, and a rule on the build is a
    // check made on each build — not "undecided", which would say every release is refused there.
    [TestMethod]
    public async Task APromotionPolicy_SaysWhoAgrees_AndWhatEachBuildIsCheckedFor()
    {
        // Given
        var (scenario, spec) = await SeedAsync();
        var policy = TestData.Policy(scenario.OwnerId, scenario.ActorId, "into-production", scope: PolicyScope.Everything);
        policy.PublishNewVersion(
            "1", PolicyEnforcement.Warn, PolicyEvaluationPhase.PromotionTime,
            [PolicyRule.Equals(PolicyFact.ArtifactIsSigned, "true")], null, null, scenario.ActorId,
            approvalRequirement: new PolicyApprovalRequirement(1));
        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();

        // When
        var gate = await GateAsync(spec, scenario.Environment);

        // Then
        Assert.IsTrue(gate.AsksAnything);
        Assert.IsFalse(gate.Holds, "A policy that asks is not one that holds every release.");

        var asked = gate.Policies.Single();
        Assert.AreEqual(policy.Id, asked.PolicyId);
        Assert.IsFalse(asked.Refuses);
        CollectionAssert.AreEqual(
            new[]
            {
                $"Asks 1 person in {scenario.Owner.Name} or a group above it to agree, other than the person who asks for the release.",
                "Checks each build: artifact.is-signed Equals true.",
                $"A build that fails asks 1 person in {scenario.Owner.Name} or a group above it to agree."
            },
            asked.Asks.ToArray(),
            string.Join(" | ", asked.Asks));
    }

    // Why: a rule nobody can decide at the gate refuses every release there, so the path says so rather than
    // promising a gate that never opens.
    [TestMethod]
    public async Task APolicyTheGateCannotDecide_RefusesEveryRelease_AndHolds()
    {
        // Given
        var (scenario, spec) = await SeedAsync();
        var policy = TestData.Policy(scenario.OwnerId, scenario.ActorId, "helm-only", scope: PolicyScope.Everything);
        policy.PublishNewVersion(
            "1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.PromotionTime,
            [PolicyRule.Equals(PolicyFact.InstanceTool, "Helm")], null, null, scenario.ActorId);
        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();

        // When
        var gate = await GateAsync(spec, scenario.Environment);

        // Then
        Assert.IsTrue(gate.Holds);
        Assert.IsTrue(gate.Policies.Single().Refuses);
        Assert.StartsWith("Refuses every release here, as it cannot be decided:", gate.Policies.Single().Asks.Single());
    }

    // Why: a freeze and a suspension hold every release whatever it carries, so the gate says both, in the words a
    // release waiting on them shows.
    [TestMethod]
    public async Task AFreezeAndASuspension_HoldTheGate()
    {
        // Given
        var (scenario, spec) = await SeedAsync();

        await using (var writing = _database.NewContext())
        {
            (await new EnvironmentRepository(writing).GetAsync(scenario.Environment.Id))!
                .FreezeReleases("Quarter-end close.", scenario.ActorId);
            (await new InstanceSpecRepository(writing).GetAsync(spec.Id))!
                .SuspendReleases("A bad migration.", [scenario.Environment.Id], null, scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        // When
        var gate = await GateAsync(spec, scenario.Environment);

        // Then
        Assert.IsTrue(gate.Holds);
        Assert.Contains("frozen — Quarter-end close", gate.Frozen ?? "");
        Assert.Contains("suspended into", gate.Suspended ?? "");
        Assert.Contains("A bad migration", gate.Suspended ?? "");
    }

    // Why: no release walks a withdrawn version, so an environment only it names has no gate to draw.
    [TestMethod]
    public async Task AnEnvironmentOnlyAWithdrawnVersionNames_HasNoGate()
    {
        // Given
        var (scenario, spec) = await SeedAsync();

        await using (var writing = _database.NewContext())
        {
            var stored = (await new InstanceSpecRepository(writing).GetAsync(spec.Id))!;
            stored.WithdrawVersion(stored.Versions.Single().Id, "Never again.", scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        // When
        await using var reading = _database.NewContext();
        var gates = await Reader(reading).Handle(new GetInstanceSpecEntryGatesQuery(spec.Id), CancellationToken.None);

        // Then
        Assert.IsEmpty(gates);
    }
}
