using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// What an environment blueprint builds that work is deployed into (ADR011): made when a level reports
/// what it built, and found again when a rollout asks where to go.
/// </summary>
/// <remarks>
/// The failure these guard against is a rollout reaching the wrong cluster — or reaching none and
/// saying nothing. Both halves of a target's connection come from different levels, so the target can only
/// exist once both have been built; and a rollout has to prefer the slot's own cluster over the account it
/// was built in, or helm is pointed at an AWS account.
/// </remarks>
[TestClass]
public class GeneratedTargetTests
{
    private OrchestratorDatabase _database = null!;
    private TranscriptFolder _transcripts = null!;

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        _transcripts = new TranscriptFolder();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _database.Dispose();
        _transcripts.Dispose();
    }

    private const string ClusterOutputs =
        """{"cluster_endpoint":"https://cluster.example","cluster_ca":"Q0E=","cluster_name":"northwind-prod"}""";

    // Why: this is the whole of §6 — the cluster read from the foundation, the namespace from the
    // slot's, reached through the account both were built in.
    [TestMethod]
    public async Task BothLevelsBuilt_MakeTheSlotsClusterTarget()
    {
        // Given
        var scenario = await SeedAsync();
        await BuildFoundationAsync(scenario, ClusterOutputs);

        // When
        await BuildSlotLevelAsync(scenario, """{"namespace":"orders-eu-west"}""");

        // Then
        var target = (await GeneratedAsync(scenario)).Single();

        Assert.AreEqual(ExecutionTargetType.KubernetesCluster, target.Type);
        Assert.AreEqual(scenario.Scenario.ExecutionTarget.Id, target.Generated!.Parent.Id);
        Assert.AreEqual(scenario.Scenario.SlotName, target.Generated.SlotName);
        var connection = (KubernetesClusterConnection)target.Connection;
        Assert.AreEqual("https://cluster.example", connection.ServerUrl);
        Assert.AreEqual(new EksCluster("northwind-prod", "eu-west-1"), connection.Eks);
        Assert.AreEqual("orders-eu-west", connection.Namespace);
    }

    // Why: the foundation alone has not said which namespace — making the target then would be
    // half a target, which a rollout fails against far from here.
    [TestMethod]
    public async Task TheFoundationAlone_MakesNoSlotTarget()
    {
        var scenario = await SeedAsync();

        await BuildFoundationAsync(scenario, ClusterOutputs);

        Assert.IsEmpty(await GeneratedAsync(scenario));
    }

    // Why: a level that did not publish a field leaves the target unmade — and recording the level still succeeds,
    // because the build it describes did.
    [TestMethod]
    public async Task AFieldNoLevelPublished_LeavesTheTargetUnmade()
    {
        var scenario = await SeedAsync();
        await BuildFoundationAsync(scenario, """{"cluster_name":"northwind-prod"}""");

        await BuildSlotLevelAsync(scenario, """{"namespace":"orders-eu-west"}""");

        Assert.IsEmpty(await GeneratedAsync(scenario));
    }

    // Why: recording the same level built twice — a slot built again by a later provision — must not mint a second
    // cluster.
    [TestMethod]
    public async Task RecordingAgain_FollowsTheSameTarget()
    {
        var scenario = await SeedAsync();
        await BuildFoundationAsync(scenario, ClusterOutputs);
        await BuildSlotLevelAsync(scenario, """{"namespace":"orders-eu-west"}""");

        await RecordSlotBuiltAsync(scenario, """{"namespace":"orders-eu-west"}""");

        Assert.HasCount(1, await GeneratedAsync(scenario));
    }

    // Why: a chart deploys into a cluster. Once the slot has one, that is where it goes — not the account
    // the cluster was built in.
    [TestMethod]
    public async Task AChart_DeploysIntoTheSlotsGeneratedCluster()
    {
        var scenario = await SeedAsync();
        await BuildFoundationAsync(scenario, ClusterOutputs);
        await BuildSlotLevelAsync(scenario, """{"namespace":"orders-eu-west"}""");

        var target = await ResolveAsync(scenario, scenario.Chart);

        Assert.IsTrue(target.IsGenerated);
        Assert.AreEqual(ExecutionTargetType.KubernetesCluster, target.Type);
    }

    // Why: before the slot has a cluster there is nowhere to put a chart, and saying so beats handing helm
    // an AWS account.
    [TestMethod]
    public async Task AChart_BeforeAnyClusterIsBuilt_IsRefused()
    {
        var scenario = await SeedAsync();

        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() =>
            ResolveAsync(scenario, scenario.Chart));

        Assert.Contains("has no kubernetes yet", error.Message);
    }

    // Why: a module runs against the account its provider names — generating a cluster does not move where
    // terraform runs.
    [TestMethod]
    public async Task AModule_StillRunsInTheRegisteredAccount()
    {
        var scenario = await SeedAsync();
        await BuildFoundationAsync(scenario, ClusterOutputs);
        await BuildSlotLevelAsync(scenario, """{"namespace":"orders-eu-west"}""");

        var target = await ResolveAsync(
            scenario, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, scenario.BlueprintVersion.Id));

        Assert.AreEqual(scenario.Scenario.ExecutionTarget.Id, target.Id);
    }

    // ── Why a target is not there ──

    // Why: an absent cluster before anything was built is expected, and must read as waiting rather than
    // as a fault.
    [TestMethod]
    public async Task BeforeAnyBuild_TheSlotsTargetIsAwaitingItsBuild()
    {
        var scenario = await SeedAsync();

        var diagnosis = (await DiagnoseAsync(scenario)).Single();

        Assert.AreEqual(TargetGenerationStatus.AwaitingBuild, diagnosis.Status);
        Assert.AreEqual(scenario.Scenario.SlotName, diagnosis.SlotName);
    }

    // Why: this is the reason that used to be worked out during the report and thrown away — a build that
    // ran and did not publish what the mapping reads.
    [TestMethod]
    public async Task AFieldNoLevelPublished_IsNamedAsTheReason()
    {
        var scenario = await SeedAsync();
        await BuildFoundationAsync(scenario, """{"cluster_name":"northwind-prod"}""");
        await BuildSlotLevelAsync(scenario, """{"namespace":"orders-eu-west"}""");

        var diagnosis = (await DiagnoseAsync(scenario)).Single();

        Assert.AreEqual(TargetGenerationStatus.Unresolved, diagnosis.Status);
        Assert.Contains(field => field.Contains("environment.outputs.cluster_endpoint"), diagnosis.Unresolved);
        Assert.IsNull(diagnosis.Target);
    }

    [TestMethod]
    public async Task OnceMade_TheTargetIsReportedAsGenerated()
    {
        var scenario = await SeedAsync();
        await BuildFoundationAsync(scenario, ClusterOutputs);
        await BuildSlotLevelAsync(scenario, """{"namespace":"orders-eu-west"}""");

        var diagnosis = (await DiagnoseAsync(scenario)).Single();

        Assert.AreEqual(TargetGenerationStatus.Generated, diagnosis.Status);
        Assert.IsNotNull(diagnosis.Target);
    }

    // ── Fixture ──

    /// <param name="Chart">A helm blueprint's version — what deploys into a cluster.</param>
    /// <param name="EnvironmentVersionId">The environment version published over the landing zone.</param>
    private sealed record FoundedScenario(
        DeliveryScenario Scenario, BlueprintVersion BlueprintVersion, EntityRef Chart, Guid EnvironmentVersionId);

    private static ValueReference Read(string written) =>
        ValueVocabulary.TryResolveConnectionReference(written, out var reference, out var error)
            ? reference
            : throw new InvalidOperationException(error);

    /// <summary>
    /// The shared scenario, republished over a landing zone whose slots each build a namespace, and which
    /// generates the slot's cluster target from both.
    /// </summary>
    private async Task<FoundedScenario> SeedAsync()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var context = _database.Context;

        var blueprint = TestData.EnvironmentBlueprint(scenario.OwnerId, scenario.ActorId, "aws-landing-zone");

        var generation = new TargetGeneration(
            EnvironmentLevel.Slot, ExecutionTargetType.KubernetesCluster, CredentialMethod.EksIamTokenExchange,
            new Dictionary<string, ValueReference>
            {
                [ConnectionFields.ServerUrl] = Read("environment.outputs.cluster_endpoint"),
                [ConnectionFields.CertificateAuthority] = Read("environment.outputs.cluster_ca"),
                [ConnectionFields.ClusterName] = Read("environment.outputs.cluster_name"),
                [ConnectionFields.Region] = Read("environment.slot.dimensions.region"),
                [ConnectionFields.Namespace] = Read("outputs.namespace")
            });

        var version = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, null, null, "seeded", scenario.ActorId,
            new BlueprintComposition(new TerraformTool(TestData.Source()), [generation]));

        // The scenario's own blueprint is a terraform module; a chart is what needs a cluster.
        var chart = TestData.Blueprint(scenario.OwnerId, scenario.ActorId, "web-service");
        var chartVersion = chart.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, null, null, "seeded", scenario.ActorId);

        context.Blueprints.AddRange(blueprint, chart);
        await context.SaveChangesAsync();

        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null,
            "sha256:" + new string('b', 64), DateTimeOffset.UtcNow);

        var environment = await context.Environments.FindAsync(scenario.Environment.Id)
            ?? throw new InvalidOperationException("The seeded environment vanished.");

        var published = environment.PublishNewVersion(
            versionTag: "2.0.0",
            blueprintVersionRef: EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, version.Id),
            targets: Hosting.On(scenario.ExecutionTarget.ToRef()),
            requiredCapabilities: null,
            allowsCrossTargetSlots: false,
            slots: [new SlotDefinition(scenario.SlotName, [SlotDimension.Parse("region=eu-west-1")])],
            declaredOutputs: null,
            inputValues: null,
            description: "builds its own clusters",
            publishedByUserId: scenario.ActorId);

        await context.SaveChangesAsync();

        return new FoundedScenario(
            scenario, version, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, chartVersion.Id), published.Id);
    }

    /// <summary>The version's provision, made and its turn taken by the first level built.</summary>
    private Guid _provision;

    private async Task BuildFoundationAsync(FoundedScenario scenario, string outputs)
    {
        _provision = await VersionProvisions.ProvisionAsync(
            _database, scenario.Scenario.Environment.Id, scenario.EnvironmentVersionId);

        await VersionProvisions.BuildAsync(_database, _transcripts.Store(), _provision, "foundation", outputs);
    }

    private Task BuildSlotLevelAsync(FoundedScenario scenario, string outputs) =>
        VersionProvisions.BuildAsync(_database, _transcripts.Store(), _provision, $"slot-{scenario.Scenario.SlotName}", outputs);

    /// <summary>Records the slot's level built once more, as a later build of it records it.</summary>
    private async Task RecordSlotBuiltAsync(FoundedScenario scenario, string outputs)
    {
        await using var writing = _database.NewContext();

        await EnvironmentLevelRecorder.RecordBuiltAsync(
            EnvironmentLevel.Slot,
            scenario.Scenario.Environment.ToRef(),
            scenario.Scenario.SlotName,
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, scenario.EnvironmentVersionId),
            outputs,
            [],
            new EnvironmentRepository(writing),
            new EnvironmentInstanceRepository(writing),
            new BlueprintRepository(writing),
            new ExecutionTargetRepository(writing),
            null,
            CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    private async Task<IReadOnlyList<ExecutionTarget>> GeneratedAsync(FoundedScenario scenario)
    {
        await using var reading = _database.NewContext();

        return await new ExecutionTargetRepository(reading)
            .GetGeneratedForEnvironmentAsync(scenario.Scenario.Environment.Id);
    }

    private async Task<IReadOnlyList<GeneratedTargetResolver.GeneratedTargetReport>> DiagnoseAsync(FoundedScenario scenario)
    {
        await using var reading = _database.NewContext();

        var environment = await reading.Environments
            .Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == scenario.Scenario.Environment.Id);

        return await GeneratedTargetResolver.DiagnoseAsync(
            environment,
            await new EnvironmentInstanceRepository(reading).GetForEnvironmentAsync(environment.Id),
            await new EnvironmentInstanceRepository(reading).GetFoundationAsync(environment.Id),
            new BlueprintRepository(reading), new ExecutionTargetRepository(reading), CancellationToken.None);
    }

    private async Task<ExecutionTarget> ResolveAsync(FoundedScenario scenario, EntityRef blueprintVersionRef)
    {
        await using var reading = _database.NewContext();

        var environment = await reading.Environments
            .Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == scenario.Scenario.Environment.Id);

        // The level first, as a request does: it is the blueprint's, and it says which key the run goes under.
        var blueprints = new BlueprintRepository(reading);
        var version = (await blueprints.GetVersionByIdAsync(blueprintVersionRef.Id))!;

        var instance = await new EnvironmentInstanceRepository(reading)
            .GetForSlotAsync(environment.Id, scenario.Scenario.SlotName);

        return (await InstanceTargetResolver.ResolveAsync(
            environment, null, scenario.Scenario.SlotName, instance, BlueprintToolResolver.ToolOf(version),
            new ExecutionTargetRepository(reading), blueprints, CancellationToken.None)).Target!;
    }
}
