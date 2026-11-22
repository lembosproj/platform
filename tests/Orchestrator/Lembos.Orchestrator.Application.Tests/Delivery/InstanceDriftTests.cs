using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// How an instance has drifted, as its page reads it: its versions, and its inputs against the values what stands was
/// applied with, worked out now.
/// </summary>
[TestClass]
public class InstanceDriftTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>The scenario's placement with a deployment standing, applied with <paramref name="inputsJson"/>.</summary>
    private async Task<DeliveryScenario> DeployedAsync(string? inputsJson)
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        await using var writing = _database.NewContext();
        var workloads = new WorkloadInstanceRepository(writing);
        var placement = (await workloads.GetAsync(scenario.Placement.Id))!;
        placement.RecordDeployment(
            new Deployment(
                EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
                placement.Desired.BlueprintVersionRef, BlueprintToolType.Terraform,
                new TerraformContext(TerraformState.Platform, "env/eu/component", []), scenario.ExecutionTarget.ToRef(),
                placement.Desired.ArtifactRef, placement.Desired.InstanceSpecVersionRef, null, null, null,
                InputsJson: inputsJson),
            rollsBack: false, scenario.ActorId);
        workloads.Update(placement);
        await writing.SaveChangesAsync();
        return scenario;
    }

    private async Task<InstanceDriftDto?> DriftAsync(Guid instanceId)
    {
        await using var reading = _database.NewContext();
        return await new GetWorkloadInstanceDriftQueryHandler(
                new WorkloadInstanceRepository(reading), new GroupExecutionRepository(reading), DeliveryScenario.Inputs(reading),
                new BlueprintRepository(reading))
            .Handle(new GetWorkloadInstanceDriftQuery(instanceId), CancellationToken.None);
    }

    // Why: the inputs can be compared only against what a deployment recorded it was applied with. Where nothing stands,
    // they must say why they are not compared rather than read as the same.
    [TestMethod]
    public async Task WhereNothingStands_TheInputsAreSaidNotToBeKnown()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);

        // When
        var drift = await DriftAsync(scenario.Placement.Id);

        // Then
        Assert.IsFalse(drift!.InputsKnown);
        Assert.Contains("Nothing stands", drift.InputsUnknownBecause!);
        Assert.IsFalse(drift.InputsDiffer);
        Assert.IsNull(drift.Deployed);
    }

    // Why: a deployment made before inputs were kept recorded none. Read as no inputs, every input now would look new.
    [TestMethod]
    public async Task ADeploymentMadeBeforeInputsWereKept_SaysSo()
    {
        // Given
        var scenario = await DeployedAsync(inputsJson: null);

        // When
        var drift = await DriftAsync(scenario.Placement.Id);

        // Then
        Assert.IsFalse(drift!.InputsKnown);
        Assert.Contains("before Lembos kept", drift.InputsUnknownBecause!);
        Assert.IsEmpty(drift.Inputs);
    }

    // Why: a dependency's outputs or an environment's values change without a new version of the instance. Compared with
    // what it was applied with, the values worked out now must show each input that differs — and make it out of date,
    // not drifted: nothing changed outside Lembos, and read as drift it would send someone looking for a hand edit.
    [TestMethod]
    public async Task InputsAppliedThatAreNotTheValuesNow_AreEachSaid_AndMakeItOutOfDateNotDrifted()
    {
        // Given
        var scenario = await DeployedAsync("""{"retired":"value"}""");

        // When
        var drift = await DriftAsync(scenario.Placement.Id);

        // Then
        Assert.IsTrue(drift!.InputsKnown, drift.InputsUnknownBecause);
        Assert.IsTrue(drift.InputsDiffer);
        Assert.IsTrue(drift.IsOutOfDate);
        Assert.IsFalse(drift.HasDrifted);
        Assert.AreEqual(InputChange.Removed, drift.Inputs.Single(input => input.Name == "retired").Change);
        Assert.IsTrue(drift.Inputs.Where(input => input.Name != "retired").All(input => input.Change == InputChange.Added));
    }

    // Why: the page reads each value by the type the version that stands declares, and lists every input it declares —
    // one never given had its default applied. Without the version's inputs, a value would have no type to read it by,
    // and an input given on neither side would not be shown at all.
    [TestMethod]
    public async Task EachInput_IsReadByTheVersionThatStands_InItsOrder_WithOneNeverGiven()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);

        await using (var writing = _database.NewContext())
        {
            var blueprints = new BlueprintRepository(writing);
            var blueprint = (await blueprints.GetAsync(scenario.Blueprint.Id))!;
            var version = blueprint.PublishNewVersion(
                "1.1.0", TestData.Source(), null,
                [
                    new InputDeclaration("size", """{"type":"string"}""", Bindings: [InputBinding.Supplied("", InputProvider.Spec)]),
                    new InputDeclaration("replicas", """{"type":"number"}""", Bindings: [InputBinding.Supplied("", InputProvider.Spec)])
                ],
                null, null, "with inputs", scenario.ActorId);
            blueprints.Update(blueprint);

            var workloads = new WorkloadInstanceRepository(writing);
            var placement = (await workloads.GetAsync(scenario.Placement.Id))!;
            placement.RecordDeployment(
                new Deployment(
                    EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
                    EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, version.Id), BlueprintToolType.Terraform,
                    new TerraformContext(TerraformState.Platform, "env/eu/component", []), scenario.ExecutionTarget.ToRef(),
                    placement.Desired.ArtifactRef, placement.Desired.InstanceSpecVersionRef, null, null, null,
                    InputsJson: """{"size":"small"}"""),
                rollsBack: false, scenario.ActorId);
            workloads.Update(placement);
            await writing.SaveChangesAsync();
        }

        // When
        var drift = (await DriftAsync(scenario.Placement.Id))!;

        // Then
        Assert.IsTrue(drift.InputsKnown, drift.InputsUnknownBecause);
        Assert.AreSequenceEqual(["size", "replicas"], drift.Inputs.Take(2).Select(input => input.Name).ToList());
        var (size, replicas) = (drift.Inputs[0], drift.Inputs[1]);
        Assert.AreEqual("""{"type":"string"}""", size.Definition?.TypeSchema);
        Assert.AreEqual("\"small\"", size.Applied);
        Assert.AreEqual(InputChange.Same, replicas.Change);
        Assert.AreEqual("""{"type":"number"}""", replicas.Definition?.TypeSchema);
    }

    // Why: before any drift check, what stands is what its deployment set, and the page shows that rather than an empty
    // tab; where no kept deployment's work says what it changed, the deployment is still said, with nothing listed.
    [TestMethod]
    public async Task WhatTheStandingDeploymentSet_IsSaid()
    {
        // Given
        var scenario = await DeployedAsync("""{"replicas":2}""");

        // When
        var drift = await DriftAsync(scenario.Placement.Id);

        // Then
        Assert.IsNotNull(drift!.Deployed);
        Assert.IsNull(drift.Deployed.LastChanged);
    }

    [TestMethod]
    public async Task AnInstanceNobodyKnows_IsNull() =>
        Assert.IsNull(await DriftAsync(Guid.CreateVersion7()));

    // ── What stands published ──

    /// <summary>
    /// The scenario's placement standing at a version of its blueprint that returns an endpoint, a password and a port,
    /// deployed by a run that recorded <paramref name="outputs"/> with the password marked sensitive.
    /// </summary>
    private async Task<DeliveryScenario> PublishedAsync(string? outputs, IReadOnlyDictionary<string, string>? types = null)
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        await using var writing = _database.NewContext();
        var blueprints = new BlueprintRepository(writing);
        var blueprint = (await blueprints.GetAsync(scenario.Blueprint.Id))!;
        var version = blueprint.PublishNewVersion(
            "1.1.0", TestData.Source(), null, null,
            [
                new OutputDeclaration("endpoint", null, null, new OwnOutput(false)),
                new OutputDeclaration("password", null, null, new OwnOutput(false)),
                new OutputDeclaration("port", """{"type":"integer"}""", null, new OwnOutput(false))
            ],
            null, "with outputs", scenario.ActorId);
        blueprints.Update(blueprint);

        var workloads = new WorkloadInstanceRepository(writing);
        var placement = (await workloads.GetAsync(scenario.Placement.Id))!;
        placement.RecordDeployment(
            new Deployment(
                EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
                EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, version.Id), BlueprintToolType.Terraform,
                new TerraformContext(TerraformState.Platform, "env/eu/component", []), scenario.ExecutionTarget.ToRef(),
                placement.Desired.ArtifactRef, placement.Desired.InstanceSpecVersionRef, null, outputs, ["password"],
                OutputTypes: types),
            rollsBack: false, scenario.ActorId);
        workloads.Update(placement);
        await writing.SaveChangesAsync();
        return scenario;
    }

    // Why: an instance's page shows what it published, and a sensitive value must never reach a page — kept in the
    // deployment for the bindings that read it, it is left out here. An output block declares no type, so the type its
    // tool reported is beside it; the version's own type stays the one it declares.
    [TestMethod]
    public async Task WhatStandsPublished_IsReadByTheVersionsOutputs_ASensitiveValueNeverLeaving()
    {
        // Given
        var scenario = await PublishedAsync(
            """{"endpoint":"db.internal","password":"s3cret","port":5432,"extra":true}""",
            new Dictionary<string, string> { ["endpoint"] = """{"type":"string"}""" });

        // When
        var outputs = (await DriftAsync(scenario.Placement.Id))!.Outputs!;

        // Then
        Assert.IsNull(outputs.NoneBecause);
        Assert.AreSequenceEqual(["endpoint", "password", "port"], outputs.Outputs.Select(output => output.Definition.Name).ToList());
        var (endpoint, password, port) = (outputs.Outputs[0], outputs.Outputs[1], outputs.Outputs[2]);
        Assert.AreEqual("\"db.internal\"", endpoint.Json);
        Assert.AreEqual("""{"type":"string"}""", endpoint.ReportedTypeSchema);
        Assert.IsTrue(password.Recorded);
        Assert.IsTrue(password.Sensitive);
        Assert.IsNull(password.Json);
        Assert.AreEqual("5432", port.Json);
        Assert.IsNull(port.ReportedTypeSchema);
    }

    // Why: an empty table reads as a version that returns nothing. Where nothing stands, the reason is said.
    [TestMethod]
    public async Task WhereNothingStands_TheOutputsSayWhy()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);

        // When
        var outputs = (await DriftAsync(scenario.Placement.Id))!.Outputs!;

        // Then
        Assert.Contains("Nothing stands here yet", outputs.NoneBecause!);
        Assert.IsEmpty(outputs.Outputs);
    }

    // Why: a run that recorded nothing leaves every output without a value; said once, the table is not read as a
    // version whose outputs are all null.
    [TestMethod]
    public async Task ARunThatRecordedNoOutputs_SaysSo()
    {
        // Given
        var scenario = await PublishedAsync(outputs: null);

        // When
        var outputs = (await DriftAsync(scenario.Placement.Id))!.Outputs!;

        // Then
        Assert.Contains("recorded no outputs", outputs.NoneBecause!);
        Assert.IsTrue(outputs.Outputs.All(output => !output.Recorded));
    }
}
