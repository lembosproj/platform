using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Infrastructure;

/// <summary>
/// A reading asked for — by a check that found the draft's artifact, or by an import — made an inspect of, the
/// module's interface recorded by the worker in batches, and the import landing with the last of them, through the
/// handlers and the database (ADR018).
/// </summary>
[TestClass]
public class SourceInterfaceHandlerTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // What TestData.Source() names, as the worker sends it back.
    private static readonly BlueprintArtifactSourceInput ReadFrom = new(Oci: new OciSourceInput("ghcr.io/lembos/charts", "web-service", "1.4.2"));

    private async Task<(Guid ActorId, Blueprint Blueprint, BlueprintVersion Draft)> SeedAsync()
    {
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context);

        var blueprint = TestData.WorkloadBlueprint(owner.Id, actor.Id, "rds", BlueprintType.Resource, BlueprintToolType.Terraform);
        var draft = blueprint.DraftNewVersion("1.0.0", TestData.Source(), null, null, actor.Id);
        blueprint.AddDraftInput(draft.Id, null, Declare.SuppliedBy(InputProvider.Spec, "legacy"), actor.Id);

        context.Blueprints.Add(blueprint);
        await context.SaveChangesAsync();

        return (actor.Id, blueprint, draft);
    }

    private async Task AskReadingAsync(BlueprintVersion draft)
    {
        await using var writing = _database.NewContext();
        await SourceReadingRequester.RequestAsync(new SourceInterfaceRepository(writing), draft, level: null, null, CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task ImportAsync(Guid actorId, ImportBlueprintDraftInterfaceCommand command)
    {
        await using var writing = _database.NewContext();

        await new ImportBlueprintDraftInterfaceCommandHandler(
                new BlueprintRepository(writing), new SourceInterfaceRepository(writing),
                new TestPrincipal(actorId), new TestOwnershipGuard())
            .Handle(command, CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    /// <summary>Makes the inspect its ask is owed, as the local trigger does, and returns its group execution.</summary>
    private async Task<(Guid? InspectId, Guid? ExecutionId)> InspectAsync(Guid versionId)
    {
        await using var writing = _database.NewContext();
        var observation = await writing.SourceInterfaces.SingleAsync(each => each.BlueprintVersionId == versionId);

        var made = await new StartInspectCommandHandler(
                new WorkflowRepository(writing), new GroupExecutionRepository(writing), new SourceInterfaceRepository(writing),
                new BlueprintRepository(writing), new TestPrincipal(null))
            .Handle(new StartInspectCommand(observation.Id), CancellationToken.None);

        await writing.SaveChangesAsync();

        if (made is not { } id)
            return (null, null);

        await using var reading = _database.NewContext();
        return (id, (await reading.GroupExecutions.SingleAsync(each => each.WorkflowId == id)).Id);
    }

    private async Task RecordAsync(Guid actorId, RecordSourceInterfaceCommand command)
    {
        await using var writing = _database.NewContext();

        await new RecordSourceInterfaceCommandHandler(
                new BlueprintRepository(writing), new SourceInterfaceRepository(writing), new GroupExecutionRepository(writing),
                new WorkflowRepository(writing), new WorkloadInstanceRepository(writing), new EnvironmentInstanceRepository(writing),
                new TestPrincipal(actorId))
            .Handle(command, CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    private async Task AdvanceAsync(Guid inspectId)
    {
        await using var writing = _database.NewContext();

        await new AdvanceWorkflowCommandHandler(
                new WorkflowRepository(writing), new GroupExecutionRepository(writing), WorkflowFixtures.CheckedSubjectResolver(writing),
                new SourceInterfaceRepository(writing), new WorkloadInstanceRepository(writing),
                new EnvironmentInstanceRepository(writing), new TestPrincipal(null))
            .Handle(new AdvanceWorkflowCommand(inspectId, 1), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    private async Task<SourceInterfaceDto?> StandingAsync(Guid versionId)
    {
        await using var reading = _database.NewContext();

        return await new GetSourceInterfaceQueryHandler(
                new SourceInterfaceRepository(reading), new WorkflowRepository(reading), new GroupExecutionRepository(reading))
            .Handle(new GetSourceInterfaceQuery(versionId), CancellationToken.None);
    }

    private async Task<StepExecution> StepAsync(Guid executionId, string stepKey)
    {
        await using var reading = _database.NewContext();
        return (await new GroupExecutionRepository(reading).GetAsync(executionId))!.FindStep(stepKey)!;
    }

    private static RecordSourceInterfaceCommand Part(Guid executionId) =>
        new(executionId, ReadFrom, "Available", "sha256:read", PublishesOutputs: true);

    // Why: the whole path an author relies on — asking, the inspect made for it, the worker's batches arriving as one
    // reading, and the import landing with the last of them — crosses the handlers and the database, where a mapping
    // mistake hides from every domain test.
    [TestMethod]
    public async Task AnImport_MakesAnInspect_AndLandsWithItsReadingsLastBatch()
    {
        // Given
        var (actorId, blueprint, draft) = await SeedAsync();
        await ImportAsync(actorId, new ImportBlueprintDraftInterfaceCommand(blueprint.Id, draft.Id, Level: null, Inputs: true));
        var asked = await StandingAsync(draft.Id);
        var (inspectId, executionId) = await InspectAsync(draft.Id);

        var first = Part(executionId!.Value) with
        {
            ExpectedInputs = 2,
            ExpectedOutputs = 1,
            Batches = 2,
            Inputs = [new ObservedInputDto("engine_version", 0, """{"type":"string"}""", Default: "\"16\"")],
            Outputs = [new ObservedOutputDto("endpoint", 0)]
        };

        // When
        await RecordAsync(actorId, first);
        var halfway = await StepAsync(executionId.Value, InspectWorkflow.StepKeys.Record);

        await RecordAsync(actorId, first with
        {
            Batch = 1,
            Inputs = [new ObservedInputDto("size", 1, """{"type":"object","properties":{"cpu":{"type":"string"}}}""", Required: true)],
            Outputs = []
        });
        await AdvanceAsync(inspectId!.Value);
        var settled = await StandingAsync(draft.Id);

        // Then
        Assert.IsTrue(asked!.ImportPending);
        Assert.IsTrue(asked.ReadPending);
        Assert.AreEqual("Unread", asked.State);
        Assert.AreEqual(StepStatus.Running, halfway.Status);
        Assert.AreEqual(new RecordInterfaceReport(1, 2), halfway.Report);

        Assert.IsFalse(settled!.ImportPending);
        Assert.IsFalse(settled.ReadPending);
        Assert.AreEqual("Read", settled.State);
        Assert.IsTrue(settled.LastImportSucceeded);
        Assert.AreEqual("Inputs: added engine_version, size; removed legacy.", settled.LastImportMessage);

        await using var after = _database.NewContext();
        var imported = (await new BlueprintRepository(after).GetAsync(blueprint.Id))!.FindVersion(draft.Id)!;
        Assert.AreSequenceEqual(["engine_version", "size"], imported.InputsAt(null).Select(input => input.Name).ToList(), SequenceOrder.InAnyOrder);
        Assert.AreEqual("cpu", imported.FindInput(level: null, "size")!.Bindings.Single().Path);
        Assert.IsEmpty(imported.OutputsAt(null), "Only inputs were asked for.");
    }

    // Why: what a module needs is never an author's to choose. Written only on an import, a draft would publish with
    // providers read from whatever module was imported last, or with none at all.
    [TestMethod]
    public async Task AFinishedReadingOfTheLevelsSource_WritesItsProviders_WithNoImport()
    {
        // Given
        var (actorId, blueprint, draft) = await SeedAsync();
        await AskReadingAsync(draft);
        var (_, executionId) = await InspectAsync(draft.Id);

        // When
        await RecordAsync(actorId, Part(executionId!.Value) with
        {
            Providers =
            [
                new ObservedProviderDto("aws", "hashicorp/aws"),
                new ObservedProviderDto("aws", "hashicorp/aws", "dns")
            ]
        });

        // Then
        await using var after = _database.NewContext();
        var read = (await new BlueprintRepository(after).GetAsync(blueprint.Id))!.FindVersion(draft.Id)!;
        var providers = Assert.IsInstanceOfType<ProvidersRead>(read.ProvidersAt(level: null));

        Assert.AreSequenceEqual(["aws", "aws.dns"], providers.Requirements.Select(provider => provider.ToString()).ToList());
        Assert.IsTrue(providers.Describes(read.Tool.Source));
        Assert.IsEmpty(read.InputsAt(null).Where(input => input.Name != "legacy"), "Nothing was imported.");
        Assert.AreEqual(StepStatus.Inactive, (await StepAsync(executionId.Value, InspectWorkflow.StepKeys.Import)).Status);
    }

    // Why: a reading of a source the level no longer names describes another module; written, it would tell the draft
    // it needs what that module needed.
    [TestMethod]
    public async Task AReadingOfAnotherSource_WritesNoProviders()
    {
        // Given
        var (actorId, blueprint, draft) = await SeedAsync();
        await AskReadingAsync(draft);
        var (_, executionId) = await InspectAsync(draft.Id);

        // When
        await RecordAsync(actorId, Part(executionId!.Value) with
        {
            ReadFrom = new(Oci: ReadFrom.Oci! with { Tag = "0.9.0" }),
            Digest = "sha256:old",
            Providers = [new ObservedProviderDto("aws", "hashicorp/aws")]
        });

        // Then
        await using var after = _database.NewContext();
        var read = (await new BlueprintRepository(after).GetAsync(blueprint.Id))!.FindVersion(draft.Id)!;
        Assert.IsNull(read.ProvidersAt(level: null));
    }

    // Why: a source that cannot be fetched is never read, so an import waiting on its reading would otherwise spin in the
    // author's sheet with no reason given.
    [TestMethod]
    public async Task AnImport_IsToldWhenItsInspectCannotFetchTheSource()
    {
        // Given
        var (actorId, blueprint, draft) = await SeedAsync();
        await ImportAsync(actorId, new ImportBlueprintDraftInterfaceCommand(blueprint.Id, draft.Id, Level: null, Outputs: true));
        var (inspectId, executionId) = await InspectAsync(draft.Id);

        // When
        await RecordAsync(actorId, new RecordSourceInterfaceCommand(
            executionId!.Value, ReadFrom, "NotFound", FetchMessage: "No such tag."));
        await AdvanceAsync(inspectId!.Value);

        // Then
        var settled = await StandingAsync(draft.Id);
        Assert.IsFalse(settled!.ImportPending);
        Assert.IsFalse(settled.LastImportSucceeded);
        StringAssert.Contains(settled.LastImportMessage, "No such tag.");
        Assert.AreEqual(StepStatus.Inactive, (await StepAsync(executionId.Value, InspectWorkflow.StepKeys.Read)).Status);
    }

    // Why: an import whose inspect never reached its import step — the version gone, the worker's retries spent — is the
    // author's latest answer; showing the import before it as the result would tell them it worked.
    [TestMethod]
    public async Task AnImportItsInspectPassedOver_IsTheLastImport_NotTheOneBeforeIt()
    {
        // Given
        var (actorId, blueprint, draft) = await SeedAsync();
        await ImportAsync(actorId, new ImportBlueprintDraftInterfaceCommand(blueprint.Id, draft.Id, Level: null, Inputs: true));
        var (first, firstExecution) = await InspectAsync(draft.Id);
        await RecordAsync(actorId, Part(firstExecution!.Value));
        await AdvanceAsync(first!.Value);

        await ImportAsync(actorId, new ImportBlueprintDraftInterfaceCommand(blueprint.Id, draft.Id, Level: null, Inputs: true));
        var (_, secondExecution) = await InspectAsync(draft.Id);

        // When
        await using (var writing = _database.NewContext())
        {
            var execution = await new GroupExecutionRepository(writing).GetAsync(secondExecution!.Value);
            foreach (var step in execution!.Steps.Where(step => !step.IsEnded).ToList())
                execution.MarkStepInactive(step.StepKey, "The version was discarded before its source was read.", null);

            await writing.SaveChangesAsync();
        }

        // Then
        var standing = await StandingAsync(draft.Id);
        Assert.IsFalse(standing!.LastImportSucceeded);
        Assert.AreEqual("Nothing was imported. The version was discarded before its source was read.", standing.LastImportMessage);
    }

    // Why: only a draft is ever imported into; an ask of a published version's level has nothing to read into, and left
    // standing it would read as a reading on its way for good.
    [TestMethod]
    public async Task AReadingAskedOfAPublishedVersion_MakesNoInspect_AndIsClosed()
    {
        // Given
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context);
        var blueprint = TestData.WorkloadBlueprint(owner.Id, actor.Id, "rds", BlueprintType.Resource, BlueprintToolType.Terraform);
        var published = blueprint.PublishNewVersion("1.0.0", TestData.Source(), null, null, null, null, null, actor.Id);
        context.Blueprints.Add(blueprint);
        await context.SaveChangesAsync();
        await AskReadingAsync(published);

        // When
        var (made, _) = await InspectAsync(published.Id);

        // Then
        Assert.IsNull(made);
        Assert.IsFalse((await StandingAsync(published.Id))!.ReadPending);
    }

    // Why: reading is no check's work, but a draft's found artifact is what an author waits to see read; were the check
    // not to ask, nothing would read the module until somebody imported.
    [TestMethod]
    public async Task ACheckThatFindsADraftsArtifact_AsksForItsReading()
    {
        // Given
        var (_, blueprint, draft) = await SeedAsync();
        var check = CheckConnectionWorkflow.For(draft, createdById: null)!;
        var fetch = WorkflowFixtures.Save(
            _database.Context, check, CheckConnectionWorkflow.GroupKeys.Version, CheckConnectionWorkflow.StepKeys.Fetch);

        // When
        await using (var writing = _database.NewContext())
        {
            await new RecordBlueprintVersionAvailabilityCommandHandler(
                    new BlueprintRepository(writing), new SourceInterfaceRepository(writing), WorkflowFixtures.CheckStepResolver(writing),
                    new TestPrincipal(null))
                .Handle(new RecordBlueprintVersionAvailabilityCommand(
                    blueprint.Id, draft.Id, "Available", ResolvedDigest: "sha256:read",
                    Fetched: [new FetchedArtifactDto(fetch, "Available", Digest: "sha256:read")]), CancellationToken.None);

            await writing.SaveChangesAsync();
        }

        // Then
        var asked = await StandingAsync(draft.Id);
        Assert.IsTrue(asked!.ReadPending);
        Assert.IsFalse(asked.ImportPending);
    }

    // Why: an output block declares no type, so a draft's import has nothing from the module to type an output with;
    // what an earlier version's instance reported with its value is the best word there is. Taken only where neither the
    // module nor the row says one, and only by a draft: a published version is never changed by what an apply found.
    [TestMethod]
    public async Task AnImport_TypesAnOutputTheModuleLeavesUntyped_ByWhatAnEarlierVersionsInstanceReported()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        BlueprintVersion draft;

        await using (var writing = _database.NewContext())
        {
            var workloads = new WorkloadInstanceRepository(writing);
            var placement = (await workloads.GetAsync(scenario.Placement.Id))!;
            placement.RecordDeployment(
                new Deployment(
                    EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
                    scenario.BlueprintVersionRef(), BlueprintToolType.Terraform,
                    new TerraformContext(TerraformState.Platform, "env/eu/db", []), scenario.ExecutionTarget.ToRef(),
                    null, placement.Desired.InstanceSpecVersionRef, null, """{"endpoint":"db.internal"}""", [],
                    OutputTypes: new Dictionary<string, string> { ["endpoint"] = """{"type":"string"}""" }),
                rollsBack: false, scenario.ActorId);
            placement.RecordObservedState(
                new ObservedState(scenario.BlueprintVersionRef(), null, null, HealthStatus.Healthy, "test"), DateTimeOffset.UtcNow);
            workloads.Update(placement);

            var blueprints = new BlueprintRepository(writing);
            var blueprint = (WorkloadBlueprint)(await blueprints.GetAsync(scenario.Blueprint.Id))!;
            draft = blueprint.DraftNewVersion("1.1.0", TestData.Source(), null, null, scenario.ActorId);
            blueprints.Update(blueprint);
            await writing.SaveChangesAsync();
        }

        await ImportAsync(scenario.ActorId, new ImportBlueprintDraftInterfaceCommand(scenario.Blueprint.Id, draft.Id, Level: null, Outputs: true));
        var (inspectId, executionId) = await InspectAsync(draft.Id);

        // When
        await RecordAsync(scenario.ActorId, Part(executionId!.Value) with
        {
            ExpectedOutputs = 2,
            Outputs = [new ObservedOutputDto("endpoint", 0), new ObservedOutputDto("port", 1)]
        });
        await AdvanceAsync(inspectId!.Value);

        // Then
        await using var after = _database.NewContext();
        var imported = (await new BlueprintRepository(after).GetAsync(scenario.Blueprint.Id))!.FindVersion(draft.Id)!;
        Assert.AreEqual("""{"type":"string"}""", imported.OutputsAt(null).Single(output => output.Name == "endpoint").TypeSchema);
        Assert.IsNull(imported.OutputsAt(null).Single(output => output.Name == "port").TypeSchema);
        Assert.IsTrue((await StandingAsync(draft.Id))!.LastImportSucceeded);
    }
}
