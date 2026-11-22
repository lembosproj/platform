using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// Where each section of an environment draft stands, read by the server — the reading the publish commands refuse
/// from, through the handlers and the database (ADR017).
/// </summary>
[TestClass]
public class EnvironmentReadinessCheckTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>A landing zone asking each environment for a CIDR and to declare its tier.</summary>
    private BlueprintVersion LandingZone(DeliveryScenario scenario)
    {
        var zone = TestData.Blueprint(scenario.Owner.Id, scenario.ActorId, "landing-zone", BlueprintType.Environment,
            BlueprintToolType.Terraform);
        var blueprintVersion = zone.PublishNewVersion(
            "1.0.0", TestData.Source(), null,
            [Declare.SuppliedBy(InputProvider.Environment, "cidr", required: true)],
            [new OutputDeclaration("tier", Source: new DeclaredOutput(sensitive: false))],
            null, null, scenario.ActorId);
        _database.Context.Blueprints.Add(zone);
        return blueprintVersion;
    }

    private static EnvironmentVersion Draft(DeliveryScenario scenario, BlueprintVersion? blueprintVersion)
    {
        // None given is one nobody can read: built from a version that is not there.
        var builtFrom = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersion?.Id ?? Guid.CreateVersion7());

        return scenario.Environment.StartDraftVersion(
            "2.0.0", builtFrom, Hosting.Entry(scenario.ExecutionTarget.ToRef()), null, null, scenario.ActorId);
    }

    private async Task<IReadOnlyList<ReadinessSectionDto>?> ReadinessAsync(DeliveryScenario scenario, Guid versionId)
    {
        await _database.Context.SaveChangesAsync();
        await using var reading = _database.NewContext();

        return await new GetEnvironmentVersionReadinessQueryHandler(
                new EnvironmentRepository(reading), new EnvironmentInstanceRepository(reading),
                new ExecutionTargetRepository(reading), new BlueprintRepository(reading), new WorkloadInstanceRepository(reading))
            .Handle(new GetEnvironmentVersionReadinessQuery(scenario.Environment.Id, versionId), CancellationToken.None);
    }

    private async Task<bool> PublishRefusedAsync(DeliveryScenario scenario, Guid versionId)
    {
        await using var writing = _database.NewContext();

        try
        {
            await new PublishExistingEnvironmentVersionCommandHandler(
                    new EnvironmentRepository(writing), new WorkflowRepository(writing), new WorkloadInstanceRepository(writing),
                    new EnvironmentInstanceRepository(writing), new BlueprintRepository(writing),
                    new ExecutionTargetRepository(writing),
                    new TestPrincipal(scenario.ActorId), new TestOwnershipGuard())
                .Handle(new PublishExistingEnvironmentVersionCommand(scenario.Environment.Id, versionId), CancellationToken.None);
            return false;
        }
        catch (OrchestratorDomainException)
        {
            return true;
        }
    }

    private static ReadinessSectionDto Section(IReadOnlyList<ReadinessSectionDto>? readiness, string section) =>
        readiness!.Single(item => item.Section == section);

    // Why: the server refuses a version built from a blueprint version that is not there (ADR014); the band has to say
    // so before the press.
    [TestMethod]
    public async Task ADraftBuiltFromAVersionThatIsGone_IsBlockedAtBuiltFrom()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var draft = Draft(scenario, blueprintVersion: null);

        // When
        var readiness = await ReadinessAsync(scenario, draft.Id);

        // Then
        var builtFrom = Section(readiness, EnvironmentSections.BuiltFrom);
        Assert.AreEqual(ReadinessState.Blocked, builtFrom.State);
        Assert.Contains("no longer exists", builtFrom.Note);
    }

    // Why: an environment version is the only place its blueprint's environment inputs are answered, and the band
    // judged that in the Portal against the resolution — a second rule beside the one publishing applies.
    [TestMethod]
    public async Task ARequiredInputLeftUnanswered_IsBlocked_AndNamed()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var draft = Draft(scenario, LandingZone(scenario));
        scenario.Environment.SetDraftOutput(draft.Id, new EnvironmentOutput("tier", "\"small\""), scenario.ActorId);

        // When
        var readiness = await ReadinessAsync(scenario, draft.Id);

        // Then
        var inputs = Section(readiness, EnvironmentSections.Inputs);
        Assert.AreEqual(ReadinessState.Blocked, inputs.State);
        Assert.Contains("'cidr'", inputs.Note);
        Assert.AreEqual(ReadinessState.Ready, Section(readiness, EnvironmentSections.DeclaredOutputs).State);
    }

    // Why: an output the blueprint leaves to every environment is a promise to what runs here; a draft not keeping it
    // is refused, and the section it belongs to is where the band has to say it.
    [TestMethod]
    public async Task AnOwedOutputNotDeclared_IsBlockedUnderDeclaredOutputs()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var draft = Draft(scenario, LandingZone(scenario));
        scenario.Environment.SetDraftInputValue(draft.Id, InputValue.Literal("cidr", "\"10.0.0.0/16\""), scenario.ActorId);

        // When
        var readiness = await ReadinessAsync(scenario, draft.Id);

        // Then
        var outputs = Section(readiness, EnvironmentSections.DeclaredOutputs);
        Assert.AreEqual(ReadinessState.Blocked, outputs.State);
        Assert.Contains("'tier'", outputs.Note);
    }

    // Why: a draft is read before anything is built from it, so a reference to a run's output is not a fault — it is
    // worth saying, and must never hold Publish back.
    [TestMethod]
    public async Task AReferenceNotProducedYet_IsACaution_AndDoesNotWithhold()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var draft = Draft(scenario, LandingZone(scenario));
        scenario.Environment.SetDraftInputValue(draft.Id, InputValue.Literal("cidr", "\"10.0.0.0/16\""), scenario.ActorId);
        scenario.Environment.SetDraftOutput(draft.Id, new EnvironmentOutput("tier", "\"small\""), scenario.ActorId);
        await _database.Context.SaveChangesAsync();
        var resolution = new EnvironmentVersionResolutionDto(
            new EnvironmentVersionValuesDto("Foundation", draft.Slots[0].Name, "{}", ["environment.outputs.vpc_id"], []), []);

        // When
        var readiness = await EnvironmentReadinessCheck.AssessAsync(
            scenario.Environment, draft, new BlueprintRepository(_database.Context),
            new ExecutionTargetRepository(_database.Context), new EnvironmentInstanceRepository(_database.Context), new WorkloadInstanceRepository(_database.Context), resolution,
            CancellationToken.None);

        // Then
        var inputs = readiness.Sections.Single(item => item.Section == EnvironmentSections.Inputs);
        Assert.AreEqual(ReadinessState.Caution, inputs.State);
        Assert.Contains("environment.outputs.vpc_id", inputs.Note);
        Assert.IsFalse(readiness.Withholds);
    }

    [TestMethod]
    public async Task APublishedVersion_HasNoReadiness()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        Assert.IsNull(await ReadinessAsync(scenario, scenario.EnvironmentVersion.Id));
    }

    // Why: the property this reading exists for — the band and publish give one answer. Each case is one rule; a rule
    // added to publish and not to readiness, or the reverse, fails here.
    [TestMethod]
    public async Task PublishRefusesExactlyWhenReadinessWithholds()
    {
        var cases = new (string Name, Action<DeliveryScenario, EnvironmentVersion> Arrange, bool WithBlueprintVersion)[]
        {
            ("no blueprint version", (_, _) => { }, false),
            ("unanswered input", (scenario, draft) =>
                scenario.Environment.SetDraftOutput(draft.Id, new EnvironmentOutput("tier", "\"small\""), scenario.ActorId), true),
            ("owed output", (scenario, draft) =>
                scenario.Environment.SetDraftInputValue(draft.Id, InputValue.Literal("cidr", "\"10.0.0.0/16\""), scenario.ActorId), true),
            ("whole", (scenario, draft) =>
            {
                scenario.Environment.SetDraftInputValue(draft.Id, InputValue.Literal("cidr", "\"10.0.0.0/16\""), scenario.ActorId);
                scenario.Environment.SetDraftOutput(draft.Id, new EnvironmentOutput("tier", "\"small\""), scenario.ActorId);
            }, true)
        };

        foreach (var (name, arrange, withBlueprintVersion) in cases)
        {
            // Given
            _database.Dispose();
            _database = new OrchestratorDatabase();
            var scenario = await DeliveryScenario.SeedAsync(_database);
            var draft = Draft(scenario, withBlueprintVersion ? LandingZone(scenario) : null);
            arrange(scenario, draft);

            // When
            var withholds = (await ReadinessAsync(scenario, draft.Id))!
                .Any(section => section.State is ReadinessState.Blocked or ReadinessState.Pending);
            var refused = await PublishRefusedAsync(scenario, draft.Id);

            // Then
            Assert.AreEqual(withholds, refused, $"'{name}': readiness and publish disagree.");
        }
    }
}
