using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Microsoft.EntityFrameworkCore;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// A published environment version is built by a provision workflow (ADR012): the foundation, then the slots on it. It
/// waits for its turn at its gate, in the order the versions were published; each level's policy step then asks
/// before-deploy policy of its own plan.
/// </summary>
/// <remarks>
/// The failures this guards against are silent: two versions built at once contend for one state and the older can land
/// last; a level built before the one under it plans against outputs that do not exist; and a provision that never takes
/// its turn leaves an environment configured and empty.
/// </remarks>
[TestClass]
public class EnvironmentProvisionTests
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

    // ── Making it ──

    // Why: a version goes only into its own environment, so it is built there, not released. The slot's level reads
    // what the foundation published, so it is laid out after it.
    [TestMethod]
    public async Task APublishedVersion_IsBuiltByAProvision_TheFoundationThenTheSlot()
    {
        // Given
        var scenario = await SeedAsync(withSlotLevel: true);

        // When
        var id = await VersionProvisions.MakeAsync(_database, scenario.EnvironmentId, scenario.VersionId);

        // Then
        var provision = await ProvisionAsync(id);
        Assert.IsTrue(provision.IsQueued);
        Assert.AreEqual(scenario.VersionId, provision.BuildsVersion!.Id);
        Assert.AreEqual(scenario.Scenario.ActorId, provision.CreatedById);
        Assert.AreSequenceEqual(
            [Keys.Gate, "foundation", SlotKey(scenario)], [.. provision.Groups.OrderBy(group => group.Order).Select(group => group.Key)]);
        CollectionAssert.AreEquivalent(
            new[] { Keys.Gate, "foundation" }, provision.FindGroup(SlotKey(scenario))!.DependsOn.ToArray());
    }

    // Why: with no slot level the foundation is the whole build of every slot.
    [TestMethod]
    public async Task WithNoSlotLevel_ItsProvisionBuildsTheFoundationAlone()
    {
        var scenario = await SeedAsync();

        var provision = await ProvisionAsync(await VersionProvisions.MakeAsync(_database, scenario.EnvironmentId, scenario.VersionId));

        Assert.AreSequenceEqual(["foundation"], [.. provision.InstanceStepGroups.Select(group => group.Key)]);
    }

    // Why: the trigger that makes it may be delivered twice; a second provision of one version would build it twice.
    [TestMethod]
    public async Task AskedAgain_AVersionKeepsItsOneProvision()
    {
        var scenario = await SeedAsync();

        var first = await VersionProvisions.MakeAsync(_database, scenario.EnvironmentId, scenario.VersionId);
        var second = await VersionProvisions.MakeAsync(_database, scenario.EnvironmentId, scenario.VersionId);

        Assert.AreEqual(first, second);
        await using var reading = _database.NewContext();
        Assert.AreEqual(1, await reading.Workflows.CountAsync());
    }

    // Why: a slot being emptied is not built — a build there would undo the drain.
    [TestMethod]
    public async Task ASlotBeingEmptied_IsLeftOut()
    {
        // Given
        var scenario = await SeedAsync();
        scenario.Scenario.SlotInstance.Drain(until: null, reason: null, scenario.Scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When
        var id = await VersionProvisions.MakeAsync(_database, scenario.EnvironmentId, scenario.VersionId);

        // Then
        Assert.AreEqual(Guid.Empty, id);
    }

    // Why: an environment's own work is drawn as a release draws an environment, so the two read alike: one box for the
    // environment, under its stage, with its gate as the door into it and its levels inside.
    [TestMethod]
    public async Task AnEnvironmentsProvision_IsDrawnInOneBoxForTheEnvironment_WithItsGateInside()
    {
        // Given
        var scenario = await SeedAsync(withSlotLevel: true);
        var id = await VersionProvisions.MakeAsync(_database, scenario.EnvironmentId, scenario.VersionId);

        // When
        await using var reading = _database.NewContext();
        var read = (await new GetWorkflowQueryHandler(new WorkflowRepository(reading), DeliveryScenario.Details(reading), DeliveryScenario.ActivitySubjects(reading))
            .Handle(new GetWorkflowQuery(id), CancellationToken.None))!;

        // Then
        var box = read.Graph.Boxes.Single(each => each.ParentKey is not null);
        Assert.IsNotNull(read.Graph.Boxes.Single(each => each.Key == box.ParentKey));
        Assert.IsTrue(read.Graph.Nodes
            .Where(node => node.GroupKey is not null)
            .All(node => node.BoxKey == box.Key), "The gate and every level are in the environment's box.");
    }

    // ── Its turn ──

    // Why: a provision waiting for its turn must not show drift before it builds, nor hold what it will build. When its
    // turn comes the levels are asked to be what the version says, and the foundation is taken in the same save.
    [TestMethod]
    public async Task OnItsTurn_TheLevelsAreAskedFor_AndTheFoundationIsTaken()
    {
        // Given
        var scenario = await SeedAsync(withSlotLevel: true);
        var id = await VersionProvisions.MakeAsync(_database, scenario.EnvironmentId, scenario.VersionId);

        Assert.AreNotEqual(scenario.VersionId, (await SlotAsync(scenario)).Desired.EnvironmentVersionRef.Id);
        Assert.IsFalse((await VersionProvisions.GroupsAsync(_database, id)).Any(execution => execution.HoldsInstance));

        // When
        await VersionProvisions.PassQueueAsync(_database, scenario.EnvironmentId);

        // Then
        var gate = await VersionProvisions.GroupAsync(_database, id, Keys.Gate);
        Assert.AreSequenceEqual([Keys.Queue], [.. gate.Steps.Select(step => step.StepKey)]);
        Assert.AreEqual(StepStatus.Succeeded, gate.Status);
        Assert.AreEqual(new AwaitQueueReport(0, 0, Waited: false), gate.FindStep(Keys.Queue)!.Report);
        Assert.IsTrue((await VersionProvisions.GroupAsync(_database, id, "foundation")).HoldsInstance);
        Assert.IsFalse((await VersionProvisions.GroupAsync(_database, id, SlotKey(scenario))).IsReached);
        Assert.AreEqual(scenario.VersionId, (await SlotAsync(scenario)).Desired.EnvironmentVersionRef.Id);
    }

    // Why: versions published in quick succession are built one after the other, in the order they were published, so
    // the last one published is what stands.
    [TestMethod]
    public async Task ALaterVersion_WaitsForTheEarlierProvision_ThenGoes()
    {
        // Given
        var scenario = await SeedAsync(withSlotLevel: true);
        var earlier = await VersionProvisions.ProvisionAsync(_database, scenario.EnvironmentId, scenario.VersionId);
        var later = await VersionProvisions.ProvisionAsync(
            _database, scenario.EnvironmentId, await RepublishAsync(scenario, region: "eu-west-2"));

        var waiting = (await VersionProvisions.GroupAsync(_database, later, Keys.Gate)).FindStep(Keys.Queue)!;
        Assert.AreEqual(StepStatus.Waiting, waiting.Status);
        Assert.AreEqual(new AwaitQueueReport(1, 0), waiting.Report);
        StringAssert.Contains(waiting.Reason, "made before it");

        // When
        await BuildAllAsync(scenario, earlier);
        await VersionProvisions.PassQueueAsync(_database, scenario.EnvironmentId);

        // Then
        var gate = await VersionProvisions.GroupAsync(_database, later, Keys.Gate);
        Assert.AreEqual(StepStatus.Succeeded, gate.Status);
    }

    // Why: once the turn has come nothing is ahead and nothing is busy, so the counts alone read the same for a provision
    // that went at once and for one that waited an hour. The queue step says which, so a reader knows why the build
    // started when it did.
    [TestMethod]
    public async Task TheQueueStep_SaysWhetherItsProvisionWaitedForItsTurn()
    {
        // Given
        var scenario = await SeedAsync(withSlotLevel: true);
        var earlier = await VersionProvisions.ProvisionAsync(_database, scenario.EnvironmentId, scenario.VersionId);
        var later = await VersionProvisions.ProvisionAsync(
            _database, scenario.EnvironmentId, await RepublishAsync(scenario, region: "eu-west-2"));

        // When
        await BuildAllAsync(scenario, earlier);
        await VersionProvisions.PassQueueAsync(_database, scenario.EnvironmentId);

        // Then
        var atOnce = (await VersionProvisions.GroupAsync(_database, earlier, Keys.Gate)).FindStep(Keys.Queue)!;
        var waited = (await VersionProvisions.GroupAsync(_database, later, Keys.Gate)).FindStep(Keys.Queue)!;
        Assert.AreEqual(StepStatus.Succeeded, atOnce.Status);
        Assert.AreEqual(new AwaitQueueReport(0, 0, Waited: false), atOnce.Report);
        Assert.AreEqual(StepStatus.Succeeded, waited.Status);
        Assert.AreEqual(new AwaitQueueReport(0, 0, Waited: true), waited.Report);
    }

    // Why: the landing zone is shared, and a change to one slot must not rebuild it — nor, in production, put a plan for
    // it in front of an approver who is being asked about something else. The slot on it goes straight on.
    [TestMethod]
    public async Task AFoundationThatStands_IsPassedOver_AndTheSlotOnItGoesStraightOn()
    {
        // Given
        var scenario = await SeedAsync(withSlotLevel: true);
        await BuildAllAsync(scenario, await VersionProvisions.ProvisionAsync(_database, scenario.EnvironmentId, scenario.VersionId));

        // When
        var id = await VersionProvisions.ProvisionAsync(
            _database, scenario.EnvironmentId, await RepublishAsync(scenario, region: "eu-west-2"));

        // Then
        var foundation = await VersionProvisions.GroupAsync(_database, id, "foundation");
        Assert.AreEqual(StepStatus.Inactive, foundation.Status);
        StringAssert.StartsWith(foundation.Steps[0].Reason, "Unchanged");
        Assert.IsTrue((await VersionProvisions.GroupAsync(_database, id, SlotKey(scenario))).HoldsInstance);
    }

    // Why: with no slot level a publish that changes nothing in the landing zone still plans it, so the account is
    // checked and the build says so; the plan finds no changes and its apply is skipped.
    [TestMethod]
    public async Task WithNoSlotLevel_AStandingFoundationIsPlannedAnyway()
    {
        // Given
        var scenario = await SeedAsync();
        await BuildAllAsync(scenario, await VersionProvisions.ProvisionAsync(_database, scenario.EnvironmentId, scenario.VersionId));

        // When
        var id = await VersionProvisions.ProvisionAsync(
            _database, scenario.EnvironmentId,
            await RepublishAsync(scenario, declaredOutputs: [new EnvironmentOutput("ingressDomain", "\"example.com\"")]));

        // Then
        Assert.IsTrue((await VersionProvisions.GroupAsync(_database, id, "foundation")).HoldsInstance);
    }

    // Why: a slot emptied while its provision waited is not built when the turn comes; and with no slot left, the
    // foundation under them is not built either — nor brought back where the environment was torn down meanwhile.
    [TestMethod]
    public async Task ASlotEmptiedWhileItsProvisionWaited_IsPassedOver_AndSoIsTheFoundationNoSlotIsLeftOn()
    {
        // Given
        var scenario = await SeedAsync(withSlotLevel: true);
        var id = await VersionProvisions.MakeAsync(_database, scenario.EnvironmentId, scenario.VersionId);

        await using (var writing = _database.NewContext())
        {
            var slot = (await new EnvironmentInstanceRepository(writing).GetAsync(scenario.Scenario.SlotInstance.Id))!;
            slot.Drain(until: null, reason: "Moving to eu-north.", scenario.Scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        // When
        await VersionProvisions.PassQueueAsync(_database, scenario.EnvironmentId);

        // Then
        Assert.AreEqual(StepStatus.Inactive, (await VersionProvisions.GroupAsync(_database, id, SlotKey(scenario))).Status);
        Assert.AreEqual(StepStatus.Inactive, (await VersionProvisions.GroupAsync(_database, id, "foundation")).Status);

        var gate = await VersionProvisions.GroupAsync(_database, id, Keys.Gate);
        Assert.AreEqual(StepStatus.Succeeded, gate.FindStep(Keys.Queue)!.Status);
        Assert.IsTrue(gate.HasPassed);
    }

    // Why: before-deploy policy is asked of each level's plan, at its policy step. A verdict that blocks fails that step
    // with the verdict, so nothing is applied there; the level built on it is never reached, and nothing is held.
    [TestMethod]
    public async Task ABeforeDeployPolicyThatBlocks_FailsTheLevelsPolicyStep_AndBuildsNothing()
    {
        // Given
        var scenario = await SeedAsync(withSlotLevel: true);
        await SeedBlockingPolicyAsync(scenario);
        var id = await VersionProvisions.ProvisionAsync(_database, scenario.EnvironmentId, scenario.VersionId);

        // When
        await PlanAsTheWorkerDoesAsync(id, "foundation");

        // Then
        Assert.IsTrue((await VersionProvisions.GroupAsync(_database, id, Keys.Gate)).HasPassed);

        var foundation = await VersionProvisions.GroupAsync(_database, id, "foundation");
        var policy = foundation.FindStep(Keys.Policy)!;
        Assert.AreEqual(StepStatus.Failed, policy.Status);
        var report = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report);
        Assert.IsTrue(report.Blocks);
        Assert.AreSequenceEqual([PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy], report.Checkpoints);
        Assert.AreNotEqual(StepStatus.Succeeded, foundation.FindStep(Keys.Apply)!.Status);
        Assert.IsFalse(foundation.HoldsInstance);

        Assert.AreEqual(StepStatus.Cancelled, (await VersionProvisions.GroupAsync(_database, id, SlotKey(scenario))).Status);
        Assert.AreEqual(AttemptStatus.Failed, (await ProvisionAsync(id)).LatestAttempt!.Status);
    }

    // Why: a freeze holds releases into an environment. The environment's own build is no release, so a freeze left on
    // while an operator fixes the landing zone must not hold the fix.
    [TestMethod]
    public async Task AFreeze_DoesNotHoldTheEnvironmentsOwnBuild()
    {
        // Given
        var scenario = await SeedAsync();
        var environment = await _database.Context.Environments.SingleAsync(candidate => candidate.Id == scenario.EnvironmentId);
        environment.FreezeReleases("Quarter end.", scenario.Scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When
        var id = await VersionProvisions.ProvisionAsync(_database, scenario.EnvironmentId, scenario.VersionId);

        // Then
        Assert.IsTrue((await VersionProvisions.GroupAsync(_database, id, "foundation")).HoldsInstance);
    }

    // ── What waits for it, and what it waits for ──

    // Why: a provision that waits for its turn holds nothing yet, and may wait a long time. Refusing a person's work at
    // a level it will build kept a draft's plan or a Recreate out for that whole wait; it is refused only once the
    // provision holds the level, as at any busy level.
    [TestMethod]
    public async Task APersonsWork_AtALevelAProvisionWaitsToBuild_IsAllowedUntilTheProvisionHoldsIt()
    {
        // Given
        var scenario = await SeedAsync();
        await VersionProvisions.MakeAsync(_database, scenario.EnvironmentId, scenario.VersionId);

        // When
        var waiting = await RefusalAtTheFoundationAsync(scenario);
        await VersionProvisions.PassQueueAsync(_database, scenario.EnvironmentId);
        var holding = await RefusalAtTheFoundationAsync(scenario);

        // Then
        Assert.IsNull(waiting);
        Assert.AreEqual("Other work is already running at the foundation. Ask again when it has finished.", holding);
    }

    private async Task<string?> RefusalAtTheFoundationAsync(Seeded scenario)
    {
        await using var reading = _database.NewContext();
        var foundation = (await new EnvironmentInstanceRepository(reading).GetFoundationAsync(scenario.EnvironmentId))!;

        return await VersionProvisions.Starter(reading).RefusalAtAsync(foundation.Id, "the foundation", CancellationToken.None);
    }

    // Why: a component or resource released into a slot whose environment is still being built would deploy onto a
    // substrate that is not there yet, and fail for a reason that settles itself minutes later.
    [TestMethod]
    public async Task AReleaseIntoTheEnvironment_WaitsWhileAProvisionBuildsIt()
    {
        // Given
        var scenario = await SeedAsync(withSlotLevel: true);
        var id = await VersionProvisions.ProvisionAsync(_database, scenario.EnvironmentId, scenario.VersionId);

        // When
        var building = await BuildingAsync(scenario);
        await BuildAllAsync(scenario, id);
        var built = await BuildingAsync(scenario);

        // Then
        StringAssert.Contains(building, "is being built: the provision of version 2.0.0 has not finished");
        Assert.IsNull(built);
    }

    // Why: a person stops a provision that waits for its turn at its gate; nothing else of it is acted on until then.
    [TestMethod]
    public async Task AProvisionWaitingForItsTurn_IsCancelledAtItsGate()
    {
        // Given
        var scenario = await SeedAsync();
        var id = await VersionProvisions.MakeAsync(_database, scenario.EnvironmentId, scenario.VersionId);
        var gate = await VersionProvisions.GroupAsync(_database, id, Keys.Gate);

        // When
        await using (var writing = _database.NewContext())
        {
            await new CancelGroupExecutionCommandHandler(
                    new GroupExecutionRepository(writing), new WorkflowRepository(writing), Subjects(writing),
                    new TestOwnershipGuard(), new TestPrincipal(scenario.Scenario.ActorId))
                .Handle(new CancelGroupExecutionCommand(gate.Id, "Published by mistake."), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        await VersionProvisions.AdvanceAsync(_database, id);

        // Then
        Assert.AreEqual(StepStatus.Cancelled, (await VersionProvisions.GroupAsync(_database, id, Keys.Gate)).Status);
        Assert.AreEqual(StepStatus.Cancelled, (await VersionProvisions.GroupAsync(_database, id, "foundation")).Status);
        Assert.AreEqual(AttemptStatus.Cancelled, (await ProvisionAsync(id)).LatestAttempt!.Status);
    }

    // Why: once a later version is in force its own provision builds it; retrying an older one would build the older
    // version over it.
    [TestMethod]
    public async Task RetryingTheProvisionOfAVersionNoLongerInForce_IsRefused()
    {
        // Given
        var scenario = await SeedAsync();
        await SeedBlockingPolicyAsync(scenario);
        var id = await VersionProvisions.ProvisionAsync(_database, scenario.EnvironmentId, scenario.VersionId);
        await PlanAsTheWorkerDoesAsync(id, "foundation");
        Assert.AreEqual(AttemptStatus.Failed, (await ProvisionAsync(id)).LatestAttempt!.Status);
        await RepublishAsync(scenario, region: "eu-west-2");

        // When
        await using var writing = _database.NewContext();
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() =>
            new RetryWorkflowCommandHandler(
                    new WorkflowRepository(writing), new EnvironmentRepository(writing), Subjects(writing),
                    new WorkloadInstanceRepository(writing), new StateFileRepository(writing),
                    DeliveryScenario.Redeploy(writing), new TestOwnershipGuard(), VersionProvisions.Starter(writing),
                    new TestPrincipal(scenario.Scenario.ActorId))
                .Handle(new RetryWorkflowCommand(id), CancellationToken.None)
                .AsTask());

        // Then
        StringAssert.Contains(refused.Message, "no longer in force");
    }

    // ── Fixture ──

    private sealed record Seeded(DeliveryScenario Scenario, BlueprintVersion BlueprintVersion, Guid VersionId)
    {
        public Guid EnvironmentId => Scenario.Environment.Id;
    }

    private static string SlotKey(Seeded scenario) => $"slot-{scenario.Scenario.SlotName}";

    /// <summary>
    /// The shared scenario, republished over a landing zone: the version an environment that attached to somebody
    /// else's cluster publishes once it builds its own.
    /// </summary>
    private async Task<Seeded> SeedAsync(bool withSlotLevel = false)
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var context = _database.Context;

        var blueprint = TestData.EnvironmentBlueprint(scenario.OwnerId, scenario.ActorId, "aws-landing-zone");

        var version = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, null, null, "seeded", scenario.ActorId,
            withSlotLevel ? new BlueprintComposition(new TerraformTool(TestData.Source()), []) : null);

        context.Blueprints.Add(blueprint);
        await context.SaveChangesAsync();

        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null, "sha256:" + new string('b', 64), DateTimeOffset.UtcNow);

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
            description: "now builds its own landing zone",
            publishedByUserId: scenario.ActorId);

        await context.SaveChangesAsync();

        return new Seeded(scenario, version, published.Id);
    }

    /// <summary>Publishes another version over the same landing zone, changing only what the test names.</summary>
    private async Task<Guid> RepublishAsync(
        Seeded scenario,
        string region = "eu-west-1",
        IReadOnlyList<EnvironmentOutput>? declaredOutputs = null)
    {
        await using var writing = _database.NewContext();

        var environment = await writing.Environments
            .Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == scenario.EnvironmentId);

        var version = environment.PublishNewVersion(
            versionTag: $"{environment.Versions.Count + 1}.0.0",
            blueprintVersionRef: EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, scenario.BlueprintVersion.Id),
            targets: environment.EffectiveVersion!.Targets,
            requiredCapabilities: null,
            allowsCrossTargetSlots: false,
            slots: [new SlotDefinition(scenario.Scenario.SlotName, [SlotDimension.Parse($"region={region}")])],
            declaredOutputs: declaredOutputs,
            inputValues: null,
            description: "republished",
            publishedByUserId: scenario.Scenario.ActorId);

        await writing.SaveChangesAsync();
        return version.Id;
    }

    /// <summary>Builds every level of a provision whose turn has come, foundation first, and ends its attempt.</summary>
    private async Task BuildAllAsync(Seeded scenario, Guid provisionId)
    {
        var store = _transcripts.Store();
        var provision = await ProvisionAsync(provisionId);

        foreach (var group in provision.InstanceStepGroups)
        {
            if ((await VersionProvisions.GroupAsync(_database, provisionId, group.Key)).IsReached)
                await VersionProvisions.BuildAsync(_database, store, provisionId, group.Key, """{"cluster_name":"seeded"}""");
        }

        Assert.AreEqual(AttemptStatus.Succeeded, (await ProvisionAsync(provisionId)).LatestAttempt!.Status);
    }

    private async Task<ProvisionWorkflow> ProvisionAsync(Guid id)
    {
        await using var reading = _database.NewContext();

        return (ProvisionWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
    }

    private async Task<SlotInstance> SlotAsync(Seeded scenario)
    {
        await using var reading = _database.NewContext();

        return (await new EnvironmentInstanceRepository(reading).GetAsync(scenario.Scenario.SlotInstance.Id))!;
    }

    private async Task<string?> BuildingAsync(Seeded scenario)
    {
        await using var reading = _database.NewContext();
        var environment = (await new EnvironmentRepository(reading).GetAsync(scenario.EnvironmentId))!;

        return await new EnvironmentBuildCheck(new WorkflowRepository(reading), new GroupExecutionRepository(reading))
            .WhyAsync(environment, [scenario.Scenario.SlotName], CancellationToken.None);
    }

    /// <summary>
    /// Runs a level's plan half as the worker does: works out its configuration, plans, and asks its policy step through
    /// its handler. Where that step fails, the steps after it are not reached, and the workflow is advanced.
    /// </summary>
    private async Task PlanAsTheWorkerDoesAsync(Guid provisionId, string groupKey)
    {
        var executionId = (await VersionProvisions.GroupAsync(_database, provisionId, groupKey)).Id;

        await using (var writing = _database.NewContext())
        {
            var workflow = (InstanceWorkflow)(await new WorkflowRepository(writing).GetAsync(provisionId))!;
            var group = workflow.InstanceStepGroupOf(groupKey)!;
            var execution = (await new GroupExecutionRepository(writing).GetAsync(executionId))!;

            execution.CompleteStep(
                Keys.Resolve, new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), $"{groupKey}-state")), null);
            execution.CompleteStep(Keys.Init, new InitReport(), null);
            execution.CompleteStep(group.PlanningStep, new PlanReport(true, 1, 0, 0), null);
            await writing.SaveChangesAsync();
        }

        await using (var writing = _database.NewContext())
        {
            await new EvaluateInstancePolicyCommandHandler(
                    new GroupExecutionRepository(writing), new WorkflowRepository(writing), DeliveryScenario.PolicyCheck(writing),
                    DeliveryScenario.Approvers(writing), new TestPrincipal(null))
                .Handle(new EvaluateInstancePolicyCommand(executionId, Keys.Policy), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        await using (var writing = _database.NewContext())
        {
            var execution = (await new GroupExecutionRepository(writing).GetAsync(executionId))!;

            if (execution.FindStep(Keys.Policy) is { Status: StepStatus.Failed })
            {
                foreach (var rest in execution.Steps.Where(step => !step.IsEnded).ToList())
                    execution.MarkStepInactive(rest.StepKey, "Not reached: a step before it did not pass.", null);
            }

            await writing.SaveChangesAsync();
        }

        await VersionProvisions.AdvanceAsync(_database, provisionId);
    }

    /// <summary>A before-deploy policy that blocks every Terraform build.</summary>
    private async Task SeedBlockingPolicyAsync(Seeded scenario)
    {
        var policy = TestData.Policy(scenario.Scenario.OwnerId, scenario.Scenario.ActorId, "charts-only", PolicyCategory.ReleaseGuard);

        policy.PublishNewVersion(
            "1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeDeploy,
            [PolicyRule.Equals(PolicyFact.InstanceTool, "helm", "Only charts are built here.")],
            null, null, scenario.Scenario.ActorId);

        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();
    }

    private static SubjectRepositories Subjects(OrchestratorDbContext context) =>
        new(new ComponentRepository(context), new ResourceRepository(context), new EnvironmentInstanceRepository(context));
}
