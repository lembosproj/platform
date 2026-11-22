using System.Text.Json.Nodes;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// What an environment version supplies to its blueprint: checked against the blueprint's rows when it is
/// published, and sent to the runs that build the environment's levels.
/// </summary>
[TestClass]
public class EnvironmentInputValueTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>What the check says, without the section each problem is filed under.</summary>
    private static IReadOnlyList<string> Problems(EnvironmentVersion version, EnvironmentBlueprintVersion blueprintVersion) =>
        [.. EnvironmentVersionInputs.Problems(version, blueprintVersion).Select(problem => problem.Note)];

    /// <summary>
    /// A landing zone that asks the environment for a node count, lets it move the instance type, reads its stage
    /// itself, leaves one input to a spec it will never have — and asks each slot for a quota.
    /// </summary>
    private static readonly InputDeclaration[] LandingZone =
    [
        new("nodeCount", """{"type":"integer"}""", Required: true,
            Bindings: [InputBinding.Supplied(string.Empty, InputProvider.Environment)]),
        new("instanceType", """{"type":"string"}""",
            Bindings: [InputBinding.Literal(string.Empty, "\"t3.small\"").WithProvider(InputProvider.Environment)]),
        Declare.Reads("stage", "environment.stage"),
        Declare.SuppliedBy(InputProvider.Spec, "replicas", """{"type":"integer"}""")
    ];

    /// <summary>What the landing zone asks of each slot.</summary>
    private static readonly InputDeclaration[] LandingZoneSlot =
    [
        new("quota", """{"type":"string"}""",
            Bindings: [InputBinding.Supplied(string.Empty, InputProvider.Environment)]),
        new("country", """{"type":"string"}""", Required: true,
            Bindings: [InputBinding.Supplied(string.Empty, InputProvider.Environment)])
    ];

    private static EnvironmentBlueprintVersion PublishLandingZone(
        Guid ownerId,
        Guid actorId,
        out EnvironmentBlueprint blueprint,
        IEnumerable<OutputDeclaration>? outputs = null)
    {
        blueprint = TestData.EnvironmentBlueprint(ownerId, actorId, "aws-landing-zone");

        return blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, LandingZone, outputs, null, "seeded", actorId,
            new BlueprintComposition(new TerraformTool(TestData.Source()), []), slotInputs: LandingZoneSlot);
    }

    private static EnvironmentVersion Draft(
        BlueprintVersion blueprintVersion,
        IEnumerable<InputValue>? values = null,
        IEnumerable<InputValue>? slotValues = null,
        string slotDimensions = "country=ie")
    {
        var environment = new DeliveryEnvironment(
            QualifiedName.Default("prod"), EnvironmentType.Dedicated, EnvironmentStage.Production,
            Guid.CreateVersion7(), null, null);

        return environment.DraftNewVersion(
            "2.0.0",
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersion.Id),
            Hosting.On(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7())),
            null, false,
            [new SlotDefinition("eu-west", [SlotDimension.Parse(slotDimensions)], inputValues: slotValues)],
            null, values, null, null);
    }

    // ── The check at publish ──

    // Why: the happy path has to stay quiet, or every refusal below could be a check that refuses everything.
    [TestMethod]
    public void ValuesTheBlueprintOpensToTheEnvironment_AreAccepted()
    {
        // Given
        var blueprintVersion = PublishLandingZone(Guid.CreateVersion7(), Guid.CreateVersion7(), out _);

        // When
        var problems = Problems(
            Draft(blueprintVersion,
                [InputValue.Literal("nodeCount", "3"), InputValue.Literal("instanceType", "\"m5.large\"")],
                [InputValue.Literal("quota", "\"small\"")]),
            blueprintVersion);

        // Then
        Assert.IsEmpty(problems);
    }

    // Why: values were stored against the blueprint and never compared with it, so a misspelt name, a value for an
    // input the blueprint answers itself, or a string where a number belongs was found by a failed plan in front of
    // whoever deployed next.
    [TestMethod]
    public void ValuesTheBlueprintDoesNotOpenToTheEnvironment_AreRefused_EachNamed()
    {
        // Given
        var blueprintVersion = PublishLandingZone(Guid.CreateVersion7(), Guid.CreateVersion7(), out _);

        // When
        var problems = Problems(
            Draft(blueprintVersion,
            [
                InputValue.Literal("nodeCont", "3"),
                InputValue.Literal("stage", "\"prod\""),
                InputValue.Literal("replicas", "2"),
                InputValue.Literal("nodeCount", "\"three\"")
            ]),
            blueprintVersion);

        // Then
        Assert.HasCount(4, problems);
        Assert.Contains(problem => problem.StartsWith("'nodeCont' is not an input", StringComparison.Ordinal), problems);
        Assert.Contains(problem => problem.Contains("'stage' is answered by the blueprint", StringComparison.Ordinal), problems);
        Assert.Contains(problem => problem.Contains("'replicas' is the developer's", StringComparison.Ordinal), problems);
        Assert.Contains(problem => problem.StartsWith("'nodeCount':", StringComparison.Ordinal), problems);
    }

    // Why: a slot's input written on the version is the likelier mistake than a misspelling, and "not an input"
    // alone would send the author looking for a typo that is not there.
    [TestMethod]
    public void AValueForTheOtherLevel_IsRefused_NamingWhereItBelongs()
    {
        // Given
        var blueprintVersion = PublishLandingZone(Guid.CreateVersion7(), Guid.CreateVersion7(), out _);

        // When
        var problems = Problems(
            Draft(blueprintVersion,
                [InputValue.Literal("nodeCount", "3"), InputValue.Literal("quota", "\"small\"")],
                [InputValue.Literal("nodeCount", "3")]),
            blueprintVersion);

        // Then
        Assert.HasCount(2, problems);
        Assert.Contains(problem => problem.Contains("input of the slot level", StringComparison.Ordinal), problems);
        Assert.Contains(problem =>
            problem.StartsWith("slot 'eu-west': 'nodeCount'", StringComparison.Ordinal)
            && problem.Contains("input of the foundation", StringComparison.Ordinal), problems);
    }

    // Why: an environment version is the only place its blueprint's environment inputs are answered, so a required
    // one left empty is a plan that fails in front of whoever deploys next rather than the author who could fix it.
    [TestMethod]
    public void ARequiredInputNothingAnswers_IsRefused_AtEachLevel()
    {
        // Given
        var blueprintVersion = PublishLandingZone(Guid.CreateVersion7(), Guid.CreateVersion7(), out _);

        // When
        var problems = Problems(Draft(blueprintVersion, slotDimensions: "region=eu-west-1"), blueprintVersion);

        // Then
        Assert.HasCount(2, problems);
        Assert.Contains(problem => problem.StartsWith("'nodeCount' is required", StringComparison.Ordinal), problems);
        Assert.Contains(problem => problem.StartsWith("slot 'eu-west': 'country' is required", StringComparison.Ordinal), problems);
    }

    // Why: a landing zone requiring a dimension promises it to everything running on it, and a slot without one
    // would leave each of those readers to its module's default there.
    [TestMethod]
    public void ASlotWithoutADimensionTheBlueprintRequires_IsRefused()
    {
        // Given
        var blueprint = TestData.EnvironmentBlueprint(Guid.CreateVersion7(), Guid.CreateVersion7(), "aws-landing-zone");
        var blueprintVersion = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, null, null, "seeded", null,
            dimensions: [new DimensionDefinition("region")]);

        // When
        var refused = Problems(Draft(blueprintVersion, slotDimensions: "country=ie"), blueprintVersion);
        var accepted = Problems(Draft(blueprintVersion, slotDimensions: "region=eu-west-1"), blueprintVersion);

        // Then
        Assert.Contains("Slot 'eu-west' carries no 'region' dimension", refused.Single());
        Assert.IsEmpty(accepted);
    }

    // Why: the resolver passes a slot dimension through to an input of the same name, so refusing one a dimension
    // answers would refuse a version that runs.
    [TestMethod]
    public void ARequiredInputASlotDimensionAnswers_IsAccepted()
    {
        // Given
        var blueprintVersion = PublishLandingZone(Guid.CreateVersion7(), Guid.CreateVersion7(), out _);

        // When
        var problems = Problems(
            Draft(blueprintVersion, [InputValue.Literal("nodeCount", "3")], slotDimensions: "country=ie"), blueprintVersion);

        // Then
        Assert.IsEmpty(problems);
    }

    // Why: a run's value wins over a declared one, so declaring or overriding a name the blueprint's run publishes
    // reads right until the first run and then is silently ignored; a name the blueprint does not publish at all is
    // how an environment offers a fact to other blueprints, and must stay declarable.
    [TestMethod]
    public void DeclaringOverWhatTheRunPublishes_IsRefused_ByTheVersionAndBySlot()
    {
        // Given
        var blueprint = TestData.EnvironmentBlueprint(Guid.CreateVersion7(), Guid.CreateVersion7(), "aws-landing-zone");
        var blueprintVersion = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null,
            [
                new OutputDeclaration("vpc_id", """{"type":"string"}"""),
                new OutputDeclaration("tier", Source: new DeclaredOutput(sensitive: false))
            ],
            null, null, null);
        var environment = new DeliveryEnvironment(
            QualifiedName.Default("prod"), EnvironmentType.Dedicated, EnvironmentStage.Production,
            Guid.CreateVersion7(), null, null);

        // When
        var draft = environment.DraftNewVersion(
            "2.0.0",
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersion.Id),
            Hosting.On(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7())),
            null, false,
            [
                new SlotDefinition("eu-west", [SlotDimension.Parse("country=ie")],
                    [new EnvironmentOutput("vpc_id", "\"vpc-1\""), new EnvironmentOutput("tier", "\"large\"")])
            ],
            [
                new EnvironmentOutput("tier", "\"small\""), new EnvironmentOutput("vpc_id", "\"vpc-0\""),
                new EnvironmentOutput("payment_provider", "\"adyen\"")
            ],
            null, null, null);

        var problems = Problems(draft, blueprintVersion);

        // Then
        Assert.HasCount(2, problems);
        Assert.Contains(problem => problem.StartsWith("this version declares 'vpc_id'", StringComparison.Ordinal), problems);
        Assert.Contains(problem => problem.StartsWith("slot 'eu-west' overrides 'vpc_id'", StringComparison.Ordinal), problems);
    }

    // ── What a run is sent ──

    // Why: an environment version's values were stored and never sent — an environment or slot run has no spec, and
    // the run's inputs were built from a spec alone — so a landing zone ran with its module defaults whatever the
    // platform team wrote.
    [TestMethod]
    public async Task TheEnvironmentsLevels_AreSentWhatTheVersionSupplies()
    {
        // Given
        var (foundationWork, slotWork) = await SeedLevelsAsync(
            [InputValue.Literal("nodeCount", "3"), InputValue.Literal("instanceType", "\"m5.large\"")],
            [InputValue.Literal("quota", "\"small\"")]);

        // When
        var foundation = JsonNode.Parse((await InputsAsync(foundationWork)).ValuesJson)!;
        var slotLevel = JsonNode.Parse((await InputsAsync(slotWork)).ValuesJson)!;

        // Then
        Assert.AreEqual(3, foundation["nodeCount"]!.GetValue<int>());
        Assert.AreEqual("m5.large", foundation["instanceType"]!.GetValue<string>());
        Assert.IsNull(foundation["quota"]);
        Assert.AreEqual("small", slotLevel["quota"]!.GetValue<string>());
        Assert.IsNull(slotLevel["nodeCount"]);
    }

    // Why: an input with a provider and an answer is a default that side may move (ADR014). Left alone, the
    // blueprint's answer is what the module gets.
    [TestMethod]
    public async Task ADefaultTheVersionLeavesAlone_IsTheBlueprints()
    {
        // Given
        var (foundation, _) = await SeedLevelsAsync([InputValue.Literal("nodeCount", "3")], null);

        // When
        var values = JsonNode.Parse((await InputsAsync(foundation)).ValuesJson)!;

        // Then
        Assert.AreEqual("t3.small", values["instanceType"]!.GetValue<string>());
    }

    // Why: Terraform's work wraps the module in a root that re-exports these names; one the environment declares is
    // no attribute of the module, and every landing zone with a Declared output failed its plan on it.
    [TestMethod]
    public async Task TheRoot_ReExportsOnlyWhatTheModulePublishes()
    {
        // Given
        var (foundation, _) = await SeedLevelsAsync(
            [InputValue.Literal("nodeCount", "3")], null,
            [
                new OutputDeclaration("vpc_id", """{"type":"string"}"""),
                new OutputDeclaration("tier", Source: new DeclaredOutput(sensitive: false))
            ],
            [new EnvironmentOutput("tier", "\"small\"")]);

        // When
        var inputs = await InputsAsync(foundation);

        // Then
        Assert.AreSequenceEqual(["vpc_id"], inputs.OutputNames.ToList());
    }

    private async Task<(InstanceFacts Foundation, InstanceFacts Slot)> SeedLevelsAsync(
        IEnumerable<InputValue>? values,
        IEnumerable<InputValue>? slotValues,
        IEnumerable<OutputDeclaration>? outputs = null,
        IEnumerable<EnvironmentOutput>? declaredOutputs = null)
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var context = _database.Context;

        var blueprintVersion = PublishLandingZone(scenario.OwnerId, scenario.ActorId, out var blueprint, outputs);
        context.Blueprints.Add(blueprint);
        await context.SaveChangesAsync();

        var environment = await context.Environments.FindAsync(scenario.Environment.Id)
            ?? throw new InvalidOperationException("The seeded environment vanished.");

        environment.PublishNewVersion(
            versionTag: "2.0.0",
            blueprintVersionRef: EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersion.Id),
            targets: Hosting.On(scenario.ExecutionTarget.ToRef()),
            requiredCapabilities: null,
            allowsCrossTargetSlots: false,
            slots: [new SlotDefinition(scenario.SlotName, null, inputValues: slotValues)],
            declaredOutputs: declaredOutputs,
            inputValues: values,
            description: "builds its own landing zone",
            publishedByUserId: scenario.ActorId);
        await context.SaveChangesAsync();

        var blueprintVersionRef = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersion.Id);
        var instanceRef = EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, scenario.SlotInstance.Id);

        InstanceFacts Level(InstanceType level) =>
            new(level, instanceRef, scenario.Environment.ToRef(), EnvironmentVersionRef: null, scenario.SlotName,
                blueprintVersionRef, BlueprintToolType.Terraform, ExecutionTargetRef: null, ToolContext: null,
                ArtifactRef: null, SpecVersionRef: null, InstanceOperation.Apply, IsRollback: false);

        return (Level(InstanceType.Foundation), Level(InstanceType.Slot));
    }

    private async Task<InstanceInputsModel> InputsAsync(InstanceFacts work)
    {
        await using var reading = _database.NewContext();
        return await DeliveryScenario.Inputs(reading).ForAsync(work, CancellationToken.None);
    }
}
