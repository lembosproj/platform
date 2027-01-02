using GreenDonut.Data;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// Taking a component or a resource away from a slot: a teardown workflow that destroys what stands there and ends the
/// placement, and for a resource only as the retention of the spec version that placed it allows (ADR005, ADR012).
/// </summary>
[TestClass]
public class TeardownTests
{
    /// <summary>One page that holds every row these tests make.</summary>
    private static readonly PagingArguments Everything = new(50);

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private static TearDownWorkloadInstanceCommandHandler TearDown(OrchestratorDbContext context, DeliveryScenario scenario) =>
        new(new WorkloadInstanceRepository(context),
            Check(context),
            new InstanceWorkflowStarter(
                new WorkflowRepository(context), new GroupExecutionRepository(context),
                DeliveryScenario.PolicyCheck(context)),
            new TestPrincipal(scenario.ActorId));

    private static TeardownRequestCheck Check(OrchestratorDbContext context) =>
        new(new WorkloadInstanceRepository(context),
            new ComponentRepository(context),
            new ResourceRepository(context),
            new InstanceSpecRepository(context),
            new BlueprintRepository(context),
            new GroupExecutionRepository(context),
            new StateFileRepository(context),
            new TestOwnershipGuard());

    /// <summary>What the instance page reads before it offers Tear down.</summary>
    private async Task<string?> RefusalReadAsync(Guid placementId)
    {
        await using var reading = _database.NewContext();

        return await new GetWorkloadInstanceTeardownRefusalQueryHandler(new WorkloadInstanceRepository(reading), Check(reading))
            .Handle(new GetWorkloadInstanceTeardownRefusalQuery(placementId), CancellationToken.None);
    }

    private async Task<Guid> TearDownAsync(DeliveryScenario scenario, Guid placementId)
    {
        await using var writing = _database.NewContext();

        var id = await TearDown(writing, scenario).Handle(
            new TearDownWorkloadInstanceCommand(placementId, "  No longer needed.  "), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    /// <summary>The resource realised in the scenario's slot, placed by a spec version with this retention.</summary>
    /// <param name="built">Whether an apply there completed, so something stands.</param>
    private async Task<WorkloadInstance> PlaceResourceAsync(DeliveryScenario scenario, RetentionPolicy? retention, bool built = false)
    {
        EntityRef? placedBy = null;

        if (retention is not null)
        {
            var spec = new InstanceSpec(
                InstanceSpecType.Resource, EntityRef.To(CatalogEntityTypes.Resource, scenario.Resource.Id), scenario.OwnerId,
                scenario.ActorId);

            var version = spec.PublishNewVersion(
                "1.0.0", scenario.BlueprintVersionRef(), null, scenario.ActorId, retention: retention);

            _database.Context.InstanceSpecs.Add(spec);
            placedBy = EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, version.Id);
        }

        var instance = WorkloadInstance.For(
            InstanceType.Resource,
            EntityRef.To(CatalogEntityTypes.Resource, scenario.Resource.Id),
            scenario.Environment.ToRef(),
            scenario.SlotInstance.Id,
            scenario.SlotName,
            new DesiredState(scenario.BlueprintVersionRef(), null, placedBy, null, null),
            scenario.OwnerId,
            scenario.ActorId);

        if (built)
        {
            instance.RecordDeployment(
                new Deployment(
                    EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
                    scenario.BlueprintVersionRef(), BlueprintToolType.Terraform,
                    new TerraformContext(TerraformState.Platform, "env/eu/resource", []), null, null, placedBy, null, null, null),
                rollsBack: false, scenario.ActorId);
        }

        _database.Context.WorkloadInstances.Add(instance);
        await _database.Context.SaveChangesAsync();

        return instance;
    }

    private async Task<(TeardownWorkflow Workflow, IReadOnlyList<GroupExecution> Ran)> ReadAsync(Guid workflowId)
    {
        await using var reading = _database.NewContext();

        var workflow = (TeardownWorkflow)(await new WorkflowRepository(reading).GetAsync(workflowId))!;
        var ran = await new GroupExecutionRepository(reading).ListForAttemptAsync(workflowId, 1);

        return (workflow, ran);
    }

    // Why: taking a placement away is a workflow a person can follow, judged by decommission policy of its plan before
    // anything is destroyed. It waits for no turn, so its group is reached at once, and the placement reads as being
    // torn down from the moment it is asked for.
    [TestMethod]
    public async Task TearingAComponentDown_MakesATeardownWorkflow_AndStartsEndingThePlacement()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);

        // When
        var id = await TearDownAsync(scenario, scenario.Placement.Id);

        // Then
        var (workflow, ran) = await ReadAsync(id);
        var group = ran.Single();

        Assert.AreEqual("No longer needed.", workflow.Reason);
        Assert.AreEqual(scenario.Component.ToRef(), workflow.Subject);
        Assert.IsNull(workflow.FindGroup(InstanceWorkflow.Keys.Gate));
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeTeardown],
            workflow.PolicyCheckpointsOf(group.GroupKey, InstanceWorkflow.Keys.Policy));
        Assert.IsTrue(group.IsReached);
        Assert.IsTrue(group.HoldsInstance);

        await using var reading = _database.NewContext();
        var placement = await reading.WorkloadInstances.SingleAsync(instance => instance.Id == scenario.Placement.Id);
        Assert.AreEqual(InstanceLifecycle.TearingDown, placement.Lifecycle);
    }

    // Why: a placement's teardown is the component's work, listed with it, and an environment lists its own work only.
    // Its title names the placement whole, as the placement's page does, wherever it is read.
    [TestMethod]
    public async Task AComponentsTeardown_IsListedOnTheComponent_NamingThePlacementWhole()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var id = await TearDownAsync(scenario, scenario.Placement.Id);

        // When
        await using var reading = _database.NewContext();
        var handler = new ListActivityQueryHandler(new WorkflowReadStore(reading), new WorkflowRepository(reading), DeliveryScenario.Details(reading), DeliveryScenario.ActivitySubjects(reading));
        var ofTheComponent = await handler.Handle(new ListActivityQuery(new ListActivityFilter(scenario.Component.Id, ["teardown"]), Everything), CancellationToken.None);
        var inTheEnvironment = await handler.Handle(new ListActivityQuery(new ListActivityFilter(scenario.Environment.Id, ["teardown"]), Everything), CancellationToken.None);

        // Then
        Assert.AreSequenceEqual([id], [.. ofTheComponent.Items.Select(row => row.Id)]);
        Assert.AreEqual(
            $"Tear down {scenario.Component.Name} in {scenario.Environment.Name}/{scenario.SlotName}",
            ofTheComponent.Items.Single().Title);
        Assert.IsEmpty(inTheEnvironment.Items);
    }

    // Why: a resource cannot be destroyed by a declaration that never considered deletion. One provisioned by hand, or
    // placed by a version whose retention protects it, is refused.
    [TestMethod]
    public async Task AResourceNoSpecPlaced_OrItsRetentionProtects_IsRefused()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var byHand = await PlaceResourceAsync(scenario, retention: null);

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => TearDownAsync(scenario, byHand.Id));

        Assert.Contains("deletion-protected by default", refused.Message);
    }

    // Why: a grace keeps a teardown asked by mistake recoverable. Nothing is planned until it is waited out, and the
    // group says until when.
    [TestMethod]
    public async Task AResourceWithAGrace_WaitsItOutBeforeItsPlan()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placed = await PlaceResourceAsync(scenario, new RetentionPolicy(false, TimeSpan.FromDays(7), false), built: true);

        var (_, ran) = await ReadAsync(await TearDownAsync(scenario, placed.Id));
        var group = ran.Single();

        Assert.AreEqual(StepStatus.Waiting, group.FindStep(InstanceWorkflow.Keys.Grace)!.Status);
        Assert.IsTrue(group.NotBefore > DateTimeOffset.UtcNow.AddDays(6));
        Assert.AreEqual(StepStatus.Pending, group.FindStep(InstanceWorkflow.Keys.Resolve)!.Status);
    }

    // Why: the AKS test waited out a database's grace, and held up its environment's teardown, although its only
    // release had failed and nothing was ever built. Where nothing stands, a grace protects nothing.
    [TestMethod]
    public async Task AResourceThatNeverStood_HasNoGrace_AndPlansAtOnce()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placed = await PlaceResourceAsync(scenario, new RetentionPolicy(false, TimeSpan.FromDays(7), false));

        var (workflow, ran) = await ReadAsync(await TearDownAsync(scenario, placed.Id));

        Assert.IsNull(((TeardownStepGroup)workflow.InstanceStepGroups.Single()).Grace);
        Assert.IsNull(ran.Single().FindStep(InstanceWorkflow.Keys.Grace));
        Assert.IsNull(ran.Single().NotBefore);
    }

    /// <summary>The state Lembos keeps at <paramref name="address"/>, whose latest version records this many resources.</summary>
    private async Task KeepStateAsync(string address, int? resources)
    {
        var file = new StateFile(address, null);
        var held = file.TryLock(new StateLock("lock", "{}", Guid.CreateVersion7(), DateTimeOffset.UtcNow));
        file.Write(
            new StateVersion(
                1, "lineage", 3, "sha256:" + new string('1', 64), "file::states/kept", held.HolderId, DateTimeOffset.UtcNow, resources),
            "lock");
        file.Unlock("lock");

        _database.Context.StateFiles.Add(file);
        await _database.Context.SaveChangesAsync();
    }

    // Why: a state that records no resources has nothing a grace could protect, though something stood there once. The
    // wait would only hold up the environment's teardown. A state whose resources could not be counted keeps its wait:
    // read as empty, it would lose a database a person could still have saved.
    [TestMethod]
    [DataRow(0, false)]
    [DataRow(2, true)]
    [DataRow(null, true)]
    public async Task AGraceIsWaitedOut_OnlyWhereTheStateMayRecordResources(int? resources, bool waits)
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placed = await PlaceResourceAsync(scenario, new RetentionPolicy(false, TimeSpan.FromDays(7), false), built: true);
        await KeepStateAsync("env/eu/resource", resources);

        // When
        var (workflow, ran) = await ReadAsync(await TearDownAsync(scenario, placed.Id));

        // Then
        Assert.AreEqual(waits, ((TeardownStepGroup)workflow.InstanceStepGroups.Single()).Grace is not null);
        Assert.AreEqual(waits, ran.Single().NotBefore is not null);
    }

    // Why: a teardown can destroy everything and then fail. Torn down again, it would wait out the whole grace a second
    // time for a state that is empty by now.
    [TestMethod]
    public async Task ATeardownRetried_WhereTheStateIsEmptyByNow_WaitsOutNoSecondGrace()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placed = await PlaceResourceAsync(scenario, new RetentionPolicy(false, TimeSpan.FromDays(7), false), built: true);
        var id = await TearDownAsync(scenario, placed.Id);

        await using (var writing = _database.NewContext())
        {
            var workflow = (await new WorkflowRepository(writing).GetAsync(id))!;
            var execution = (await new GroupExecutionRepository(writing).ListForAttemptAsync(id, 1)).Single();
            execution.Cancel("The Worker stopped.", null);
            workflow.EndAttempt(1, AttemptStatus.Failed, null, null);
            await writing.SaveChangesAsync();
        }

        await KeepStateAsync("env/eu/resource", resources: 0);

        // When
        await using (var writing = _database.NewContext())
        {
            await new RetryWorkflowCommandHandler(
                    new WorkflowRepository(writing), new EnvironmentRepository(writing), DeliveryScenario.Subjects(writing),
                    new WorkloadInstanceRepository(writing), new StateFileRepository(writing), DeliveryScenario.Redeploy(writing),
                    new TestOwnershipGuard(),
                    new InstanceWorkflowStarter(
                        new WorkflowRepository(writing), new GroupExecutionRepository(writing), DeliveryScenario.PolicyCheck(writing)),
                    new TestPrincipal(scenario.ActorId))
                .Handle(new RetryWorkflowCommand(id), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var again = (await new GroupExecutionRepository(reading).ListForAttemptAsync(id, 2)).Single();
        Assert.AreEqual(StepStatus.Inactive, again.FindStep(InstanceWorkflow.Keys.Grace)!.Status);
        Assert.IsNull(again.NotBefore);
        Assert.IsTrue(again.IsReached);
    }

    // Why: whoever may tear a placement down may decide its grace need not be waited out, and the audit log keeps why.
    // The destroy still asks decommission policy afterwards, so skipping waits for nobody's approval that policy asks.
    [TestMethod]
    public async Task SkippingTheGrace_PassesItWithTheReason_AndLeavesThePlanToPolicy()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placed = await PlaceResourceAsync(scenario, new RetentionPolicy(false, TimeSpan.FromDays(7), false), built: true);
        var (_, ran) = await ReadAsync(await TearDownAsync(scenario, placed.Id));

        // When
        await SkipGraceAsync(scenario, ran.Single().Id, "Its data was moved already.");

        // Then
        var (_, after) = await ReadAsync(ran.Single().WorkflowId);
        var grace = after.Single().FindStep(InstanceWorkflow.Keys.Grace)!;
        Assert.AreEqual(StepStatus.Skipped, grace.Status);
        Assert.AreEqual("Grace skipped: Its data was moved already.", grace.Reason);
        Assert.AreEqual(StepStatus.Pending, after.Single().FindStep(InstanceWorkflow.Keys.Policy)!.Status);

        await using var reading = _database.NewContext();
        var audited = await reading.AuditLog.SingleAsync(entry => entry.EventName == "group-execution-grace-skipped");
        StringAssert.Contains(audited.Description, "Its data was moved already");
    }

    private async Task SkipGraceAsync(DeliveryScenario scenario, Guid groupExecutionId, string reason)
    {
        await using var writing = _database.NewContext();

        await new SkipGraceCommandHandler(
                new GroupExecutionRepository(writing),
                new WorkflowRepository(writing),
                new SubjectRepositories(
                    new ComponentRepository(writing), new ResourceRepository(writing), new EnvironmentInstanceRepository(writing)),
                new TestOwnershipGuard(),
                new TestPrincipal(scenario.ActorId))
            .Handle(new SkipGraceCommand(groupExecutionId, reason), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    // Why: a snapshot asked for first is the blueprint's to take. One that cannot be told to would destroy the data the
    // retention exists to keep.
    [TestMethod]
    public async Task ASnapshotTheBlueprintCannotTake_IsRefused()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placed = await PlaceResourceAsync(scenario, new RetentionPolicy(false, null, snapshotBeforeDecommission: true));

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => TearDownAsync(scenario, placed.Id));

        Assert.Contains("retention.snapshotBeforeDestroy", refused.Message);
    }

    // Why: nothing cascades. A component still standing beside the resource it reads would fail its next rollout.
    [TestMethod]
    public async Task AResourceAStandingComponentDependsOn_IsRefused()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placed = await PlaceResourceAsync(scenario, new RetentionPolicy(false, null, false));

        scenario.Component.ReplaceDependencies([CatalogDependency.OnResource(scenario.Resource.Id)], scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => TearDownAsync(scenario, placed.Id));

        Assert.Contains(scenario.Component.Name.ToString(), refused.Message);
    }

    // Why: the instance page offers Tear down where it would be accepted, and says why not where it would be refused.
    // Read apart from the request, the page offered an act refused only once its reason was typed and sent.
    [TestMethod]
    public async Task ThePageReadsTheRefusalTheRequestMakes()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placed = await PlaceResourceAsync(scenario, new RetentionPolicy(false, null, false));
        var whileFree = await RefusalReadAsync(placed.Id);

        scenario.Component.ReplaceDependencies([CatalogDependency.OnResource(scenario.Resource.Id)], scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When
        var read = await RefusalReadAsync(placed.Id);
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => TearDownAsync(scenario, placed.Id));

        // Then
        Assert.IsNull(whileFree);
        Assert.AreEqual(refused.Message, read);
    }

    // Why: taking data away is held for a second person wherever it happens — by the seeded guard, at decommission
    // time. The group's policy step asks it of the destroy it planned, and waits there for the person it asks for.
    [TestMethod]
    public async Task AResourceTeardown_IsHeldByTheSeededGuard()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database, stage: Domain.Aggregates.Delivery.Environments.EnvironmentStage.Development);
        await scenario.SeedBuiltInPoliciesAsync(_database.Context);
        var placed = await PlaceResourceAsync(scenario, new RetentionPolicy(false, null, false));
        var id = await TearDownAsync(scenario, placed.Id);

        // When
        var policy = await PlanAndAskPolicyAsync(id, scenario);

        // Then
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        var report = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report);
        Assert.IsTrue(report.Verdicts.Any(verdict =>
            verdict is { EvaluationPhase: PolicyEvaluationPhase.BeforeTeardown, RequiresApproval: true }));
        Assert.IsNotEmpty(report.Approvals!.Requirements);
    }

    // Why: a person asking to take a placement away learns at once that decommission policy blocks it. Made anyway, the
    // teardown would hold the placement, read as being torn down, and fail at its policy step.
    [TestMethod]
    public async Task ATeardownADecommissionPolicyBlocks_IsRefused_AndRecordsNothing()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var policy = TestData.Policy(scenario.OwnerId, scenario.ActorId, "charts-only", PolicyCategory.ReleaseGuard);
        policy.PublishNewVersion(
            "1", PolicyEnforcement.Enforce, PolicyEvaluationPhase.BeforeTeardown,
            [PolicyRule.Equals(PolicyFact.InstanceTool, "helm", "Only charts are taken away here.")],
            null, null, scenario.ActorId);
        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => TearDownAsync(scenario, scenario.Placement.Id));

        // Then
        Assert.Contains("Blocked by policy", refused.Message);
        await using var reading = _database.NewContext();
        Assert.IsFalse(await reading.Workflows.OfType<TeardownWorkflow>().AnyAsync());
        var placement = await reading.WorkloadInstances.SingleAsync(instance => instance.Id == scenario.Placement.Id);
        Assert.AreNotEqual(InstanceLifecycle.TearingDown, placement.Lifecycle);
    }

    /// <summary>
    /// Runs the teardown's plan half as the worker would, up to its policy step, asks that step through its handler, and
    /// reads it back.
    /// </summary>
    private async Task<StepExecution> PlanAndAskPolicyAsync(Guid workflowId, DeliveryScenario scenario)
    {
        var executionId = (await ReadAsync(workflowId)).Ran.Single().Id;

        await using (var writing = _database.NewContext())
        {
            var workflow = (TeardownWorkflow)(await new WorkflowRepository(writing).GetAsync(workflowId))!;
            var group = workflow.InstanceStepGroups.Single();
            var execution = (await new GroupExecutionRepository(writing).GetAsync(executionId))!;

            execution.CompleteStep(
                InstanceWorkflow.Keys.Resolve,
                new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), "teardown-state")),
                scenario.ActorId);
            execution.CompleteStep(InstanceWorkflow.Keys.Init, new InitReport(), scenario.ActorId);
            execution.CompleteStep(group.PlanningStep, new PlanReport(true, 0, 0, 1), scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        await using (var writing = _database.NewContext())
        {
            await new EvaluateInstancePolicyCommandHandler(
                    new GroupExecutionRepository(writing), new WorkflowRepository(writing), DeliveryScenario.PolicyCheck(writing),
                    DeliveryScenario.Approvers(writing), new TestPrincipal(null))
                .Handle(new EvaluateInstancePolicyCommand(executionId, InstanceWorkflow.Keys.Policy), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        return (await ReadAsync(workflowId)).Ran.Single().FindStep(InstanceWorkflow.Keys.Policy)!;
    }

    // Why: the end of a teardown is the Orchestrator's. Once what stood is destroyed, the placement ends, what stood
    // reads as decommissioned, and the state the platform kept for it goes with it.
    [TestMethod]
    public async Task Decommissioning_EndsThePlacement_AndDeletesTheStateThePlatformKept()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var id = await TearDownAsync(scenario, scenario.Placement.Id);
        const string address = "kept-state-address";
        var store = new KeptObjects();

        await using (var writing = _database.NewContext())
        {
            var workflow = (TeardownWorkflow)(await new WorkflowRepository(writing).GetAsync(id))!;
            var group = workflow.InstanceStepGroups.Single();
            var execution = (await new GroupExecutionRepository(writing).ListForAttemptAsync(id, 1))
                .Single(candidate => candidate.GroupKey == group.Key);

            execution.CompleteStep(
                InstanceWorkflow.Keys.Resolve,
                new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), address)),
                scenario.ActorId);
            execution.CompleteStep(InstanceWorkflow.Keys.Init, new InitReport(), scenario.ActorId);
            execution.CompleteStep(
                group.PlanningStep,
                group.PlanningStep == InstanceWorkflow.Keys.Diff ? new DiffReport(true, 1) : new PlanReport(true, 0, 0, 1),
                scenario.ActorId);
            execution.CompletePolicyStep(
                InstanceWorkflow.Keys.Policy,
                new EvaluatePolicyReport([PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeTeardown], []),
                scenario.ActorId);
            execution.CompleteStep(
                group.ChangingStep, StepReport.EmptyFor(group.Steps.Single(step => step.Key == group.ChangingStep).Type)!, scenario.ActorId);

            var file = new StateFile(address, null);
            var runId = Guid.CreateVersion7();
            var held = file.TryLock(new StateLock("lock", "{}", runId, DateTimeOffset.UtcNow));
            var key = await store.PutAsync(file.Id, [1, 2, 3]);
            file.Write(new StateVersion(1, "lineage", 3, "sha256:00", key, runId, DateTimeOffset.UtcNow), held.Id);
            file.Unlock(held.Id);
            writing.StateFiles.Add(file);

            await writing.SaveChangesAsync();
        }

        // When
        await using (var writing = _database.NewContext())
        {
            var execution = (await new GroupExecutionRepository(writing).ListForAttemptAsync(id, 1)).Single();

            await new DecommissionInstanceCommandHandler(
                    new GroupExecutionRepository(writing), new WorkflowRepository(writing), new WorkloadInstanceRepository(writing),
                    new EnvironmentInstanceRepository(writing), new ExecutionTargetRepository(writing), new StateFileRepository(writing),
                    store, new TestPrincipal(scenario.ActorId))
                .Handle(new DecommissionInstanceCommand(execution.Id, InstanceWorkflow.Keys.Decommission), CancellationToken.None);

            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var placement = await reading.WorkloadInstances.SingleAsync(instance => instance.Id == scenario.Placement.Id);
        var ended = (await new GroupExecutionRepository(reading).ListForAttemptAsync(id, 1)).Single();

        Assert.AreEqual(InstanceLifecycle.TornDown, placement.Lifecycle);
        Assert.IsFalse(await reading.StateFiles.AnyAsync(file => file.Address == address));
        Assert.IsTrue(store.IsEmpty);
        Assert.AreEqual(new DecommissionReport(1), ended.FindStep(InstanceWorkflow.Keys.Decommission)!.Report);
        Assert.IsTrue(ended.HasPassed);
        Assert.IsFalse(ended.HoldsInstance);
    }

    // Why: a teardown stopped before its destroy took nothing away, so the placement stands again. Left as being torn
    // down, it would read as going for ever, and a rollout would never reach it.
    [TestMethod]
    public async Task ATeardownCancelledBeforeItsDestroy_KeepsThePlacement_AndCannotBeRetried()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var id = await TearDownAsync(scenario, scenario.Placement.Id);

        // When
        await using (var writing = _database.NewContext())
        {
            var workflow = (TeardownWorkflow)(await new WorkflowRepository(writing).GetAsync(id))!;
            var ran = await new GroupExecutionRepository(writing).ListForAttemptAsync(id, 1);
            ran.Single().Cancel("Not now.", scenario.ActorId);

            await TeardownCheck.KeepUntouchedAsync(
                workflow, AttemptStatus.Cancelled, ran, new WorkloadInstanceRepository(writing), new EnvironmentInstanceRepository(writing),
                scenario.ActorId, CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        var placement = await reading.WorkloadInstances.SingleAsync(instance => instance.Id == scenario.Placement.Id);
        Assert.AreNotEqual(InstanceLifecycle.TearingDown, placement.Lifecycle);
    }

    // Why: a teardown still holds the placement until it ends. Keeping it from under the running workflow would leave
    // the workflow destroying something that reads as standing.
    [TestMethod]
    public async Task APlacementARunningTeardownHolds_CannotBeKept()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await TearDownAsync(scenario, scenario.Placement.Id);

        await using var writing = _database.NewContext();

        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => new KeepPlacementCommandHandler(
                new GroupExecutionRepository(writing), new ComponentRepository(writing),
                new ResourceRepository(writing), new WorkloadInstanceRepository(writing), new TestPrincipal(scenario.ActorId),
                new TestOwnershipGuard())
            .Handle(new KeepPlacementCommand("Component", scenario.Component.Id, scenario.Environment.Id, scenario.SlotName),
                CancellationToken.None)
            .AsTask());

        Assert.Contains("still running", refused.Message);
    }

    /// <summary>The store, in memory: a version's bytes by the key it was kept under.</summary>
    private sealed class KeptObjects : IStateObjectStore
    {
        private readonly Dictionary<string, byte[]> _kept = [];

        public bool IsEmpty => _kept.Count == 0;

        public Task<string> PutAsync(Guid stateFileId, byte[] content, CancellationToken ct = default)
        {
            var key = $"file::states/{stateFileId:N}/{Guid.CreateVersion7():N}";
            _kept[key] = content;
            return Task.FromResult(key);
        }

        public Task<byte[]?> GetAsync(string objectKey, CancellationToken ct = default) =>
            Task.FromResult(_kept.GetValueOrDefault(objectKey));

        public Task DeleteAsync(string objectKey, CancellationToken ct = default)
        {
            _kept.Remove(objectKey);
            return Task.CompletedTask;
        }
    }
}
