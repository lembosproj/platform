using System.Text.Json.Nodes;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// What a run's module is called with, resolved by the Orchestrator from what it holds.
/// </summary>
/// <remarks>
/// The Worker used to resolve this itself, from GraphQL reads, with its own copy of the vocabulary, and handed the
/// result back for planning to record. These are the same answers, from the
/// one resolver, over the aggregates themselves.
/// </remarks>
[TestClass]
public class InstanceInputResolverTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>
    /// A chart that reads who this is and which image, mounts its database password from a vault, and leaves its settings
    /// and replicas to the spec.
    /// </summary>
    private static readonly InputDeclaration[] ChartSchema =
    [
        Declare.Members("image", null, ("repository", "artifact.repository"), ("digest", "artifact.digest")),
        Declare.Members("lembos", null, ("environment", "environment.name"), ("slot", "environment.slot.name")),
        Declare.Secret("database", "secret/{{ environment.name }}/checkout", "password"),
        Declare.SuppliedBy(InputProvider.Spec, "config"),
        Declare.SuppliedBy(InputProvider.Spec, "replicas")
    ];

    private sealed record Seeded(DeliveryScenario Scenario, InstanceFacts Work);

    /// <summary>A rollout through the chart above, with the spec's resolved values — its settings among them — on its placement.</summary>
    private async Task<Seeded> SeedRolloutAsync()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var context = _database.Context;

        var chart = TestData.Blueprint(scenario.OwnerId, scenario.ActorId, "web-service");
        var version = chart.PublishNewVersion(
            "1.0.0", TestData.Source(), null, ChartSchema,
            [
                Declare.OutputTemplated("endpoint", "{{ release.name }}.{{ release.namespace }}"),
                new OutputDeclaration("password", Source: new SecretOutput("{{ release.name }}-db", "password")),
                new OutputDeclaration("credentials", Source: new SecretOutput("{{ release.name }}-db")),
                new OutputDeclaration("address", Source: new ExtractOutput(
                    "networking.k8s.io/v1", "Ingress", "{{ release.name }}-web", ".status.loadBalancer.ingress[0].hostname"))
            ],
            null, "seeded", scenario.ActorId);
        context.Blueprints.Add(chart);

        // What the spec version came to at this placement: the base the chart's declared values lay over.
        var desired = scenario.Placement.Desired;
        scenario.Placement.SetDesiredState(
            new DesiredState(
                EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, version.Id),
                desired.ArtifactRef, desired.InstanceSpecVersionRef, desired.EnvironmentVersionRef,
                """{"replicas":2,"config":{"logLevel":"debug"},"image":{"digest":"sha256:stale"}}"""),
            scenario.ActorId);
        await context.SaveChangesAsync();

        var work = new InstanceFacts(
            InstanceType.Component,
            EntityRef.To(CatalogEntityTypes.Component, scenario.Component.Id),
            scenario.Environment.ToRef(),
            EnvironmentVersionRef: null,
            scenario.SlotName,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, version.Id),
            BlueprintToolType.Helm,
            ExecutionTargetRef: null,
            new HelmContext(scenario.Component.Name.Name, "checkout"),
            scenario.Artifact.ToRef(),
            SpecVersionRef: null,
            InstanceOperation.Apply,
            IsRollback: false);

        return new Seeded(scenario, work);
    }

    private async Task<InstanceInputsModel> InputsAsync(InstanceFacts work)
    {
        await using var reading = _database.NewContext();
        return await DeliveryScenario.Inputs(reading).ForAsync(work, CancellationToken.None);
    }

    // Why: the whole of what a rollout's chart is called with, in one place — who this is and which build from
    // the work, replicas and settings from the spec, the secret as the reference the chart mounts, and the platform's
    // answer standing where the spec named the same member.
    [TestMethod]
    public async Task ARollout_IsCalledWithItsBlueprintsValues_OverItsSpecs()
    {
        var (scenario, work) = await SeedRolloutAsync();

        var inputs = await InputsAsync(work);
        var values = JsonNode.Parse(inputs.ValuesJson)!;

        Assert.AreEqual(scenario.Artifact.Digest, values["image"]!["digest"]!.GetValue<string>());
        Assert.AreEqual(scenario.Artifact.Repository, values["image"]!["repository"]!.GetValue<string>());
        Assert.AreEqual(scenario.SlotName, values["lembos"]!["slot"]!.GetValue<string>());
        Assert.AreEqual(2, values["replicas"]!.GetValue<int>());
        Assert.AreEqual("debug", values["config"]!["logLevel"]!.GetValue<string>());
        Assert.AreEqual(
            $"secret/{scenario.Environment.Name.Name}/checkout",
            values["database"]!["secretRef"]!["vault"]!.GetValue<string>());
        Assert.AreEqual("password", values["database"]!["secretRef"]!["key"]!.GetValue<string>());

        // A templated output is the platform's reading after the install, not something the tool re-exports.
        Assert.IsEmpty(inputs.OutputNames);
        Assert.IsEmpty(inputs.Unresolved);
    }

    // Why: Terraform refuses an argument a module has no variable for. A blueprint that declares no inputs was sent a
    // guessed name, stamp and stage, so a module taking none of them — one whose variables all have defaults — failed
    // at init, however it was written.
    [TestMethod]
    public async Task AFoundationThatDeclaresNoInputs_IsSentNone()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        var work = new InstanceFacts(
            InstanceType.Foundation,
            EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, scenario.SlotInstance.Id),
            scenario.Environment.ToRef(),
            EnvironmentVersionRef: null,
            scenario.SlotName,
            scenario.BlueprintVersionRef(),
            BlueprintToolType.Terraform,
            ExecutionTargetRef: null,
            ToolContext: null,
            ArtifactRef: null,
            SpecVersionRef: null,
            InstanceOperation.Apply,
            IsRollback: false);

        var values = JsonNode.Parse((await InputsAsync(work)).ValuesJson)!.AsObject();

        Assert.IsEmpty(values);
    }

    // Why: a chart publishes nothing of its own, so a Helm rollout completed with no outputs and nothing could
    // depend on it. The release it is installed as is the group's, worked out by its first step, and what it produced
    // is read from the mappings its blueprint declares (ADR012).
    [TestMethod]
    public async Task AChartsInstall_ProducesWhatItsMappingsSay_OfTheReleaseItRecorded()
    {
        var (scenario, work) = await SeedRolloutAsync();

        await using var reading = _database.NewContext();
        var outputs = await DeliveryScenario.Inputs(reading).OutputsAsync(work, CancellationToken.None);

        Assert.IsNotNull(outputs);
        Assert.AreEqual(
            $"{scenario.Component.Name.Name}.checkout",
            JsonNode.Parse(outputs.Json!)!["endpoint"]!.GetValue<string>());
    }

    // Why: a consumer mounts a secret output where the chart's release put it. Read without its namespace it mounts
    // nothing, and a whole secret handed a key would mount one value of it, or fail where the key is absent.
    [TestMethod]
    public async Task AChartsSecretOutput_IsWhereTheReleasePutIt_OneKeysValueOrTheWholeSecret()
    {
        // Given
        var (scenario, work) = await SeedRolloutAsync();

        // When
        await using var reading = _database.NewContext();
        var outputs = JsonNode.Parse((await DeliveryScenario.Inputs(reading).OutputsAsync(work, CancellationToken.None))!.Json!)!;

        // Then
        var name = $"{scenario.Component.Name.Name}-db";
        Assert.AreEqual(
            $$"""{"key":"password","name":"{{name}}","namespace":"checkout"}""",
            outputs["password"]!["secretRef"]!.ToJsonString());
        Assert.AreEqual(
            $$"""{"name":"{{name}}","namespace":"checkout"}""",
            outputs["credentials"]!["secretRef"]!.ToJsonString());
    }

    // Why: the Worker reads the objects it is sent, by the names the Orchestrator worked out. Sent the template, it would
    // ask the cluster for an object called '{{ release.name }}-web', which never exists.
    [TestMethod]
    public async Task AChartsExtractOutputs_AreSentWithTheirObjectsNamed()
    {
        // Given
        var (scenario, work) = await SeedRolloutAsync();

        // When
        await using var reading = _database.NewContext();
        var extraction = (await DeliveryScenario.Inputs(reading).ForAsync(work, CancellationToken.None)).Extractions.Single();

        // Then
        Assert.AreEqual("address", extraction.Output);
        Assert.AreEqual($"{scenario.Component.Name.Name}-web", extraction.Name);
        Assert.AreEqual(".status.loadBalancer.ingress[0].hostname", extraction.Path);
        Assert.AreEqual(5, extraction.Segments.Count);
        Assert.AreEqual(0, extraction.Segments[3].Index);
    }

    // Why: what a status step reads is recorded as the chart's outputs. Kept under any name it sent, a step could publish
    // an output its blueprint never promised, and a consumer would read it as if it had.
    [TestMethod]
    public async Task WhatTheStatusStepRead_IsKeptOnlyUnderTheExtractOutputsTheLevelDeclares()
    {
        // Given
        var (_, work) = await SeedRolloutAsync();

        // When
        await using var reading = _database.NewContext();
        var outputs = JsonNode.Parse((await DeliveryScenario.Inputs(reading).OutputsAsync(
            work, CancellationToken.None, extracted: """{"address":"web.elb.example.com","endpoint":"forged","stray":1}"""))!.Json!)!;

        // Then
        Assert.AreEqual("web.elb.example.com", outputs["address"]!.GetValue<string>());
        Assert.AreNotEqual("forged", outputs["endpoint"]!.GetValue<string>());
        Assert.IsNull(outputs["stray"]);
    }
}
