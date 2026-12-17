using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// Emptying a slot and tearing it down, and tearing an environment down: a drain workflow that waits for the slot to
/// empty and then destroys its level, and a teardown workflow that drains every slot and takes the foundation last
/// (ADR005, ADR012).
/// </summary>
/// <remarks>
/// The failures these guard against are the expensive type. Destroying a slot with work still placed in it
/// takes that work away from somebody who never agreed; destroying the landing zone while another slot
/// stands on it takes that slot too; and a teardown that stops half way leaves infrastructure nobody is
/// recorded as owning.
/// </remarks>
[TestClass]
public class TeardownTests
{
    private OrchestratorDatabase _database = null!;
    private TranscriptFolder _transcripts = null!;

    /// <summary>Who acts — the scenario's actor, set once it is seeded.</summary>
    private Guid _actorId;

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

    private const string SecondSlot = "eu-north";

    // Why: destroying a slot destroys what is placed in it, which is its owners' call, not the slot's. The drain waits
    // for them and says how many still stand; only once the last has left is the slot's own level destroyed.
    [TestMethod]
    public async Task DrainingABuiltSlot_WaitsForWhatStandsThere_ThenTearsDownItsLevel()
    {
        // Given
        var scenario = await SeedBuiltAsync(terminatePlacement: false);
        await AddLiveSlotAsync(scenario, SecondSlot);
        var slotName = scenario.Scenario.SlotName;

        // When
        var id = await DrainAsync(scenario);
        await PassEmptyAsync(id, slotName);

        // Then
        var drain = await GroupAsync(id, DrainStepGroup.KeyOf(slotName));
        Assert.IsTrue(drain.HoldsInstance);
        Assert.AreEqual(scenario.Scenario.SlotInstance.Id, drain.InstanceId);
        Assert.AreEqual(StepStatus.Waiting, drain.FindStep(InstanceWorkflow.Keys.Empty)!.Status);
        Assert.AreEqual(new AwaitEmptyReport(null, 1), drain.FindStep(InstanceWorkflow.Keys.Empty)!.Report);
        Assert.IsFalse((await GroupAsync(id, LevelKey(slotName))).IsReached);
        Assert.AreEqual(SlotStatus.Draining, (await InstanceAsync(scenario)).State);

        // The placement leaves, and the drain looks again as the trigger would.
        await LeaveAsync(scenario);
        await PassEmptyAsync(id, slotName);

        Assert.AreEqual(StepStatus.Succeeded, (await GroupAsync(id, DrainStepGroup.KeyOf(slotName))).FindStep(InstanceWorkflow.Keys.Empty)!.Status);
        Assert.IsTrue((await GroupAsync(id, LevelKey(slotName))).IsReached);
    }

    // Why: tearing one slot down is not tearing the environment down. Even from its last slot, the landing zone
    // stays — destroying it is a different act, with a different scope. The slot's own way in goes with it, rather than
    // being left listed as a cluster that no longer exists.
    [TestMethod]
    public async Task ASlotTeardown_EndsTheSlot_AndNeverTakesTheFoundation()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        await AddLiveSlotAsync(scenario, SecondSlot);
        var id = await DrainAsync(scenario);
        await PassEmptyAsync(id, scenario.Scenario.SlotName);

        // When
        await DestroyAsync(id, LevelKey(scenario.Scenario.SlotName));

        // Then
        var slot = await InstanceAsync(scenario);
        Assert.AreEqual(InstanceLifecycle.TornDown, slot.Lifecycle);
        Assert.AreEqual(DeploymentEnding.Decommissioned, slot.Deployments.Last().Ending);

        await using var reading = _database.NewContext();
        var foundation = (await new EnvironmentInstanceRepository(reading).GetFoundationAsync(scenario.Scenario.Environment.Id))!;
        Assert.AreEqual(InstanceLifecycle.Live, foundation.Lifecycle);
        Assert.IsNotNull(foundation.Deployment);

        Assert.IsEmpty(await new ExecutionTargetRepository(reading)
            .GetGeneratedForEnvironmentAsync(scenario.Scenario.Environment.Id));
        Assert.IsTrue(await reading.AuditLog.AnyAsync(entry => entry.EventName == "execution-target-removed"));
        Assert.AreEqual(AttemptStatus.Succeeded, (await new WorkflowRepository(reading).GetAsync(id))!.LatestAttempt!.Status);
    }

    // Why: a slot kept once it is empty is one the environment still needs: nothing is destroyed, it asks no policy, and
    // it stays drained until somebody makes it schedulable again.
    [TestMethod]
    public async Task ADrainThatKeepsTheSlot_EndsOnceEmpty_AndDestroysNothing()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        await AddLiveSlotAsync(scenario, SecondSlot);

        // When
        var id = await DrainAsync(scenario, keepSlot: true);
        await PassEmptyAsync(id, scenario.Scenario.SlotName);

        // Then
        await using var reading = _database.NewContext();
        var workflow = (DrainWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
        Assert.IsTrue(workflow.KeepsSlot);
        Assert.IsNull(workflow.FindGroup(InstanceWorkflow.Keys.Gate));
        Assert.AreEqual(AttemptStatus.Succeeded, workflow.LatestAttempt!.Status);

        var slot = await InstanceAsync(scenario);
        Assert.AreEqual(InstanceLifecycle.Live, slot.Lifecycle);
        Assert.AreEqual(SlotStatus.Draining, slot.State);
        Assert.IsNotNull(slot.Deployment);
    }

    // Why: a drain stopped before anything was destroyed took nothing away, so the slot takes work again. Left draining,
    // it would read as being emptied for ever by a drain nobody runs.
    [TestMethod]
    public async Task ADrainCancelledBeforeItsDestroy_MakesTheSlotSchedulableAgain()
    {
        // Given
        var scenario = await SeedBuiltAsync(terminatePlacement: false);
        await AddLiveSlotAsync(scenario, SecondSlot);
        var id = await DrainAsync(scenario);

        // When
        await using (var writing = _database.NewContext())
        {
            var drain = (await new GroupExecutionRepository(writing).ListForAttemptAsync(id, 1))
                .Single(execution => execution.GroupKey == DrainStepGroup.KeyOf(scenario.Scenario.SlotName));
            drain.RequestCancel("Not now.", _actorId);
            await writing.SaveChangesAsync();
        }

        await AdvanceAsync(id);

        // Then
        var slot = await InstanceAsync(scenario);
        Assert.AreEqual(SlotStatus.Schedulable, slot.State);
        Assert.AreEqual(InstanceLifecycle.Live, slot.Lifecycle);
    }

    // Why: a slot a drain holds goes back to taking work only by cancelling the drain. Uncordoned beneath it, the drain
    // would go on and destroy a slot that reads as open for new work.
    [TestMethod]
    public async Task UncordoningASlotADrainHolds_IsRefused()
    {
        // Given
        var scenario = await SeedBuiltAsync(terminatePlacement: false);
        await AddLiveSlotAsync(scenario, SecondSlot);
        await DrainAsync(scenario);

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => UncordonAsync(scenario));

        // Then
        Assert.AreEqual(
            $"Slot '{scenario.Scenario.SlotName}' is draining. Cancel the drain to keep the slot.", refused.Message);
    }

    // Why: once the slot is empty the drain goes on to destroy it, and cancelling keeps the slot only until that destroy
    // starts. Told only to cancel the drain, a person would look for a drain that has already passed.
    [TestMethod]
    public async Task UncordoningASlotItsDrainTearsDown_IsRefused_SayingItIsBeingTornDown()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        await AddLiveSlotAsync(scenario, SecondSlot);
        var id = await DrainAsync(scenario);
        await PassEmptyAsync(id, scenario.Scenario.SlotName);

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => UncordonAsync(scenario));

        // Then
        Assert.AreEqual(
            $"Slot '{scenario.Scenario.SlotName}' is being torn down. Cancel the teardown before its destroy starts to keep "
            + "the slot.",
            refused.Message);
    }

    // Why: every instance group holds its slot while it works, a draft's plan included. Read as a drain, a plan would
    // refuse the uncordon of a slot whose drain already ended, and send the person to cancel a drain that is not there.
    [TestMethod]
    public async Task ASlotAPlanHolds_IsNotDraining_SoAKeptSlotMayBeUncordoned()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        await AddLiveSlotAsync(scenario, SecondSlot);
        var id = await DrainAsync(scenario, keepSlot: true);
        await PassEmptyAsync(id, scenario.Scenario.SlotName);

        await using (var writing = _database.NewContext())
        {
            var held = (await new EnvironmentInstanceRepository(writing).GetAsync(scenario.Scenario.SlotInstance.Id))!;
            var standing = held.Deployment!;

            await Starter(writing).MakeQuestionAsync(
                DraftVersionPreviewWorkflow.For(
                    scenario.Scenario.Environment.ToRef(),
                    [
                        new PreviewStepGroup(
                            InstanceType.Slot, held.ToRef(), scenario.Scenario.Environment.ToRef(), held.SlotName,
                            standing.ToolType, standing.BlueprintVersionRef, standing.EnvironmentVersionRef!)
                    ],
                    "sha256:draft",
                    _actorId),
                _ => $"'{held.SlotName}'",
                _actorId,
                CancellationToken.None);

            await writing.SaveChangesAsync();
        }

        // When
        await UncordonAsync(scenario);

        // Then
        Assert.AreEqual(SlotStatus.Schedulable, (await InstanceAsync(scenario)).State);
    }

    // Why: an environment's teardown drains every slot so nothing new lands, and takes the landing zone only after every
    // slot standing on it is gone. It waits for no turn, so it has no gate: each level's policy step asks decommission
    // policy of its own destroy.
    [TestMethod]
    public async Task AnEnvironmentTeardown_DrainsEverySlot_AndTakesTheFoundationLast()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        await AddLiveSlotAsync(scenario, SecondSlot);
        var slotName = scenario.Scenario.SlotName;

        // When
        var id = await TearDownEnvironmentAsync(scenario);

        // Then
        await using var reading = _database.NewContext();
        var workflow = (TeardownWorkflow)(await new WorkflowRepository(reading).GetAsync(id))!;
        Assert.AreEqual(scenario.Scenario.Environment.ToRef(), workflow.Subject);
        Assert.AreEqual(PolicyEvaluationPhase.BeforeTeardown, workflow.GatePhase);
        Assert.AreSequenceEqual(
            [DrainStepGroup.KeyOf(slotName), LevelKey(slotName), DrainStepGroup.KeyOf(SecondSlot), "foundation"],
            [.. workflow.Groups.Select(group => group.Key)]);
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeTeardown],
            workflow.PolicyCheckpointsOf("foundation", InstanceWorkflow.Keys.Policy));
        CollectionAssert.IsSubsetOf(
            new[] { DrainStepGroup.KeyOf(slotName), LevelKey(slotName), DrainStepGroup.KeyOf(SecondSlot) },
            workflow.FindGroup("foundation")!.DependsOn.ToList());

        // The slot with no level of its own ends as soon as it is empty; the other waits for its level.
        Assert.IsTrue(workflow.DrainStepGroups.Single(drain => drain.SlotName == SecondSlot).EndsSlot);
        Assert.IsTrue(await reading.SlotInstances.AllAsync(slot => slot.State == SlotStatus.Draining));
    }

    // Why: something still placed is no longer a reason to refuse: the teardown waits for its owners to move it, as a
    // drain does, and destroys nothing of theirs.
    [TestMethod]
    public async Task AnEnvironmentTeardown_WithAWorkloadPlaced_WaitsForIt()
    {
        var scenario = await SeedBuiltAsync(terminatePlacement: false);

        var id = await TearDownEnvironmentAsync(scenario);
        await PassEmptyAsync(id, scenario.Scenario.SlotName);

        var drain = await GroupAsync(id, DrainStepGroup.KeyOf(scenario.Scenario.SlotName));
        Assert.AreEqual(StepStatus.Waiting, drain.FindStep(InstanceWorkflow.Keys.Empty)!.Status);
        Assert.IsFalse((await GroupAsync(id, "foundation")).IsReached);
    }

    // Why: a teardown that stopped half way would leave a cluster nobody is recorded as owning. Driven to its end, every
    // slot and the foundation read as gone, and what each built reads as decommissioned.
    [TestMethod]
    public async Task AnEnvironmentTeardown_EndsEverySlot_ThenTheFoundation()
    {
        var scenario = await SeedBuiltAsync();
        await AddLiveSlotAsync(scenario, SecondSlot);

        await TearDownCompletelyAsync(scenario, SecondSlot);

        await using var reading = _database.NewContext();
        Assert.IsTrue(await reading.SlotInstances.AllAsync(instance => instance.Lifecycle == InstanceLifecycle.TornDown));

        var foundation = (await new EnvironmentInstanceRepository(reading).GetFoundationAsync(scenario.Scenario.Environment.Id))!;
        Assert.AreEqual(InstanceLifecycle.TornDown, foundation.Lifecycle);
        Assert.IsNull(foundation.Deployment);
    }

    // Why: in production a teardown is held for two people — it is the one act on the page that publishing again cannot
    // undo. The seeded teardown guard says so at each level's policy step, of the destroy it planned, as policy rather
    // than as a rule in the request path.
    [TestMethod]
    public async Task InProduction_AnEnvironmentTeardown_AsksForTwoPeople()
    {
        // Given
        var scenario = await SeedBuiltAsync(stage: EnvironmentStage.Production);
        await scenario.Scenario.SeedBuiltInPoliciesAsync(_database.Context);
        var id = await TearDownEnvironmentAsync(scenario);
        await PassEmptyAsync(id, scenario.Scenario.SlotName);

        // When
        await PlanDestroyAsync(id, LevelKey(scenario.Scenario.SlotName));

        // Then
        var policy = (await GroupAsync(id, LevelKey(scenario.Scenario.SlotName))).FindStep(InstanceWorkflow.Keys.Policy)!;
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        var report = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report);
        Assert.AreSequenceEqual([PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeTeardown], report.Checkpoints);
        Assert.AreEqual(2, report.Approvals!.Requirements.Max(asked => asked.Required));
    }

    // Why: a torn-down slot comes back as the version declares it now, and is built from nothing — the foundation
    // first, since the environment teardown took that too, and the slot's level once the foundation stands under it.
    [TestMethod]
    public async Task RecreatingATornDownSlot_LaysOutTheFoundation_ThenTheSlotLevel()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        await TearDownCompletelyAsync(scenario);
        var slotKey = LevelKey(scenario.Scenario.SlotName);

        // When
        var workflow = await RecreatedAsync(scenario);

        // Then
        var instance = await InstanceAsync(scenario);
        Assert.AreEqual(InstanceLifecycle.Pending, instance.Lifecycle);
        Assert.AreEqual(SlotStatus.Schedulable, instance.State);
        Assert.IsEmpty(instance.RealizationOutputs);

        CollectionAssert.AreEqual(
            new[] { "foundation", slotKey },
            workflow.Groups.Select(group => group.Key).ToArray());
        CollectionAssert.Contains(workflow.FindGroup(slotKey)!.DependsOn.ToList(), "foundation");
        Assert.IsTrue((await GroupAsync(workflow.Id, "foundation")).HoldsInstance);
        Assert.IsFalse((await GroupAsync(workflow.Id, slotKey)).HoldsInstance);
    }

    // Why: a slot torn down on its own left the foundation standing, so recreating it builds only its own level — and
    // that level reads environment.outputs.cluster_name, which the foundation published once, when it was built.
    // Without it carried back, the slot's plan failed on a missing argument.
    [TestMethod]
    public async Task RecreatingASlotTornDownOnItsOwn_BuildsOnlyItsLevel_WithTheFoundationsOutputs()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        await AddLiveSlotAsync(scenario, SecondSlot);
        var id = await DrainAsync(scenario);
        await PassEmptyAsync(id, scenario.Scenario.SlotName);
        await DestroyAsync(id, LevelKey(scenario.Scenario.SlotName));

        // When
        var workflow = await RecreatedAsync(scenario);

        // Then
        CollectionAssert.AreEqual(
            new[] { LevelKey(scenario.Scenario.SlotName) },
            workflow.Groups.Select(group => group.Key).ToArray());

        var outputs = (await InstanceAsync(scenario)).RealizationOutputs.Select(output => output.Name).ToList();
        CollectionAssert.IsSubsetOf(new[] { "cluster_name", "cluster_endpoint" }, outputs);
    }

    // Why: what a level builds is what the slot's work reads. The foundation's values reach the slot before its level
    // plans, the slot stands once its level is built, and the target a teardown removed is generated afresh from what
    // the rebuilt levels now publish rather than revived.
    [TestMethod]
    public async Task BuildingARecreatedSlot_PublishesWhatEachLevelBuilt_AndGeneratesItsTargetAgain()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        Guid original;

        await using (var before = _database.NewContext())
        {
            original = (await new ExecutionTargetRepository(before)
                .GetGeneratedForEnvironmentAsync(scenario.Scenario.Environment.Id)).Single().Id;
        }

        await TearDownCompletelyAsync(scenario);
        var workflow = await RecreatedAsync(scenario);

        // When
        await BuildAsync(workflow.Id, "foundation", ClusterOutputs);
        var onTheFoundation = await InstanceAsync(scenario);
        await BuildAsync(workflow.Id, LevelKey(scenario.Scenario.SlotName), """{"namespace":"orders-eu-west"}""");

        // Then
        CollectionAssert.IsSubsetOf(
            new[] { "cluster_name", "cluster_endpoint" },
            onTheFoundation.RealizationOutputs.Select(output => output.Name).ToList());
        Assert.AreEqual(InstanceLifecycle.Pending, onTheFoundation.Lifecycle);

        var built = await InstanceAsync(scenario);
        Assert.AreEqual(InstanceLifecycle.Live, built.Lifecycle);
        Assert.IsTrue(built.Observed.Matches(built.Desired));
        CollectionAssert.IsSubsetOf(
            new[] { "cluster_name", "namespace" }, built.RealizationOutputs.Select(output => output.Name).ToList());

        await using var reading = _database.NewContext();
        var foundation = (await new EnvironmentInstanceRepository(reading).GetFoundationAsync(scenario.Scenario.Environment.Id))!;
        Assert.IsTrue(foundation.Observed.Matches(foundation.Desired));

        var target = (await new ExecutionTargetRepository(reading)
            .GetGeneratedForEnvironmentAsync(scenario.Scenario.Environment.Id)).Single();
        Assert.AreEqual(ExecutionTargetStatus.Active, target.Status);
        Assert.AreNotEqual(original, target.Id);
    }

    // Why: a foundation's group is about the environment's foundation, which is no slot. Looked up as one, a person
    // acting on it — approving, rejecting, cancelling — was told it did not exist.
    [TestMethod]
    public async Task AFoundationsGroup_IsActedOnThroughItsEnvironment()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        await TearDownCompletelyAsync(scenario);
        var workflow = await RecreatedAsync(scenario);
        var foundation = await GroupAsync(workflow.Id, "foundation");

        // When
        await using (var writing = _database.NewContext())
        {
            await new CancelGroupExecutionCommandHandler(
                    new GroupExecutionRepository(writing),
                    new WorkflowRepository(writing),
                    new SubjectRepositories(
                        new ComponentRepository(writing), new ResourceRepository(writing),
                        new EnvironmentInstanceRepository(writing)),
                    new TestOwnershipGuard(),
                    new TestPrincipal(_actorId))
                .Handle(new CancelGroupExecutionCommand(foundation.Id, "Not now."), CancellationToken.None);

            await writing.SaveChangesAsync();
        }

        // Then
        Assert.AreEqual(StepStatus.Cancelled, (await GroupAsync(workflow.Id, "foundation")).Status);
    }

    // Why: a version published while a Recreate builds the foundation would contend with it for the foundation's state.
    // Its provision waits for its turn instead, saying what it waits for, and goes once the Recreate has finished.
    [TestMethod]
    public async Task AVersionsProvision_WhileARecreateBuildsTheFoundation_WaitsForIt()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        await AddLiveSlotAsync(scenario, SecondSlot);
        await TearDownCompletelyAsync(scenario, SecondSlot);
        await RecreatedAsync(scenario);

        // When
        var provision = await VersionProvisions.ProvisionAsync(
            _database, scenario.Scenario.Environment.Id, await RepublishAsync(scenario));

        // Then
        var queue = (await GroupAsync(provision, InstanceWorkflow.Keys.Gate)).FindStep(InstanceWorkflow.Keys.Queue)!;
        Assert.AreEqual(StepStatus.Waiting, queue.Status);
        StringAssert.Contains(queue.Reason, "the foundation");
        Assert.AreEqual(new AwaitQueueReport(0, 2), queue.Report);
    }

    // Why: after the AKS test's teardown the slot read "draining" over a slot that was gone, and the Recreate sheet
    // said it would come back schedulable. A completed teardown leaves no decision about where work may land.
    [TestMethod]
    public async Task AnEnvironmentTeardown_ThatCompletes_ClearsItsSlotsDrain()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        await AddLiveSlotAsync(scenario, SecondSlot);

        // When
        await TearDownCompletelyAsync(scenario, SecondSlot);

        // Then
        await using var reading = _database.NewContext();
        Assert.IsTrue(await reading.SlotInstances.AllAsync(slot =>
            slot.Lifecycle == InstanceLifecycle.TornDown && slot.State == SlotStatus.Schedulable && slot.StateReason == null));
    }

    // Why: bringing a torn-down environment back took a Recreate per slot, found only on each slot. A Rebuild builds the
    // foundation and every slot the teardown took, in one provision, each slot after the foundation it stands on.
    [TestMethod]
    public async Task RebuildingATornDownEnvironment_LaysOutTheFoundation_ThenEveryTornDownSlot()
    {
        // Given
        var scenario = await SeedBuiltAsync();
        await AddLiveSlotAsync(scenario, SecondSlot);
        await TearDownCompletelyAsync(scenario, SecondSlot);
        var slotKey = LevelKey(scenario.Scenario.SlotName);

        // When
        await RebuildAsync(scenario);

        // Then
        await using var reading = _database.NewContext();
        Assert.IsTrue(await reading.SlotInstances.AllAsync(slot => slot.Lifecycle == InstanceLifecycle.Pending));

        var workflow = (ProvisionWorkflow)(await new WorkflowRepository(reading).GetLatestAsync(
            WorkflowType.Provision, scenario.Scenario.Environment.ToRef()))!;
        Assert.AreSequenceEqual(
            ["foundation", slotKey, LevelKey(SecondSlot)],
            [.. workflow.Groups.Select(group => group.Key)]);
        CollectionAssert.Contains(workflow.FindGroup(slotKey)!.DependsOn.ToList(), "foundation");
        CollectionAssert.Contains(workflow.FindGroup(LevelKey(SecondSlot))!.DependsOn.ToList(), "foundation");
    }

    // Why: a Rebuild of an environment whose foundation stands would quietly bring back a slot somebody tore down on
    // its own; that slot comes back with its Recreate, said aloud.
    [TestMethod]
    public async Task RebuildingAnEnvironmentThatStands_IsRefused()
    {
        // Given
        var scenario = await SeedBuiltAsync();

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RebuildAsync(scenario));

        // Then
        StringAssert.Contains(refused.Message, "is not torn down");
    }

    // Why: a slot still standing has nothing to come back from.
    [TestMethod]
    public async Task RecreatingASlotThatStands_IsRefused()
    {
        var scenario = await SeedBuiltAsync();

        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() =>
            RecreateAsync(scenario.Scenario.SlotInstance.Id));
    }

    // ── Workflows ──

    /// <summary>The key of the group that tears down a slot's own level.</summary>
    private static string LevelKey(string slotName) => $"slot-{slotName}";

    private InstanceWorkflowStarter Starter(OrchestratorDbContext context) =>
        new(new WorkflowRepository(context), new GroupExecutionRepository(context),
            DeliveryScenario.PolicyCheck(context));

    /// <summary>Drains the scenario's slot, through the command.</summary>
    private async Task<Guid> DrainAsync(BuiltScenario scenario, bool keepSlot = false)
    {
        await using var writing = _database.NewContext();

        var id = await new DrainSlotCommandHandler(
                new EnvironmentRepository(writing),
                new EnvironmentInstanceRepository(writing),
                new GroupExecutionRepository(writing),
                Starter(writing),
                new TestPrincipal(_actorId),
                new TestOwnershipGuard(),
                TimeProvider.System)
            .Handle(
                new DrainSlotCommand(scenario.Scenario.Environment.Id, scenario.Scenario.SlotName, KeepSlot: keepSlot),
                CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    private async Task UncordonAsync(BuiltScenario scenario)
    {
        await using var writing = _database.NewContext();

        await new UncordonSlotCommandHandler(
                new EnvironmentRepository(writing),
                new EnvironmentInstanceRepository(writing),
                new GroupExecutionRepository(writing),
                new TestPrincipal(_actorId),
                new TestOwnershipGuard())
            .Handle(new UncordonSlotCommand(scenario.Scenario.Environment.Id, scenario.Scenario.SlotName), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    private async Task<Guid> TearDownEnvironmentAsync(BuiltScenario scenario)
    {
        await using var writing = _database.NewContext();

        var id = await new TearDownEnvironmentCommandHandler(
                new EnvironmentRepository(writing),
                new EnvironmentInstanceRepository(writing),
                Starter(writing),
                new TestPrincipal(_actorId),
                new TestOwnershipGuard())
            .Handle(
                new TearDownEnvironmentCommand(scenario.Scenario.Environment.Id, "Moving to the shared account."),
                CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    /// <summary>
    /// Tears the environment down to its end: each slot empties, each slot level and then the foundation is destroyed.
    /// </summary>
    private async Task TearDownCompletelyAsync(BuiltScenario scenario, params string[] slotsWithNoLevel)
    {
        var id = await TearDownEnvironmentAsync(scenario);

        await PassEmptyAsync(id, scenario.Scenario.SlotName);
        foreach (var slotName in slotsWithNoLevel)
            await PassEmptyAsync(id, slotName);

        await DestroyAsync(id, LevelKey(scenario.Scenario.SlotName));
        await DestroyAsync(id, "foundation");
    }

    private async Task<GroupExecution> GroupAsync(Guid workflowId, string groupKey)
    {
        await using var reading = _database.NewContext();

        return (await new GroupExecutionRepository(reading).ListForAttemptAsync(workflowId, 1))
            .Single(execution => execution.GroupKey == groupKey);
    }

    /// <summary>Looks at a drain's slot, as the trigger does when it is reached or a placement leaves.</summary>
    private async Task PassEmptyAsync(Guid workflowId, string slotName)
    {
        var drain = await GroupAsync(workflowId, DrainStepGroup.KeyOf(slotName));

        await using (var writing = _database.NewContext())
        {
            await new PassEmptyCommandHandler(
                    new GroupExecutionRepository(writing),
                    new WorkflowRepository(writing),
                    new EnvironmentInstanceRepository(writing),
                    new WorkloadInstanceRepository(writing),
                    new ExecutionTargetRepository(writing),
                    new TestPrincipal(null))
                .Handle(new PassEmptyCommand(drain.Id), CancellationToken.None);

            await writing.SaveChangesAsync();
        }

        await AdvanceAsync(workflowId);
    }

    private async Task AdvanceAsync(Guid workflowId)
    {
        await using var writing = _database.NewContext();

        await new AdvanceWorkflowCommandHandler(
                new WorkflowRepository(writing),
                new GroupExecutionRepository(writing),
                WorkflowFixtures.CheckedSubjectResolver(writing),
                new SourceInterfaceRepository(writing),
                new WorkloadInstanceRepository(writing),
                new EnvironmentInstanceRepository(writing),
                new TestPrincipal(null))
            .Handle(new AdvanceWorkflowCommand(workflowId, 1), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    /// <summary>
    /// Runs a teardown group's plan half as the worker would, up to its policy step, and asks that step through its
    /// handler.
    /// </summary>
    private async Task PlanDestroyAsync(Guid workflowId, string groupKey)
    {
        var executionId = (await GroupAsync(workflowId, groupKey)).Id;

        await using (var writing = _database.NewContext())
        {
            var workflow = (InstanceWorkflow)(await new WorkflowRepository(writing).GetAsync(workflowId))!;
            var group = workflow.InstanceStepGroupOf(groupKey)!;
            var execution = (await new GroupExecutionRepository(writing).GetAsync(executionId))!;

            execution.CompleteStep(
                InstanceWorkflow.Keys.Resolve,
                new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), $"{groupKey}-state")),
                _actorId);
            execution.CompleteStep(InstanceWorkflow.Keys.Init, new InitReport(), _actorId);
            execution.CompleteStep(group.PlanningStep, new PlanReport(true, 0, 0, 1), _actorId);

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
    }

    /// <summary>
    /// Runs a teardown group's steps as the worker would, destroying what its level built, then ends its instance through
    /// the command and advances the workflow.
    /// </summary>
    private async Task DestroyAsync(Guid workflowId, string groupKey)
    {
        var executionId = (await GroupAsync(workflowId, groupKey)).Id;

        await using (var writing = _database.NewContext())
        {
            var workflow = (InstanceWorkflow)(await new WorkflowRepository(writing).GetAsync(workflowId))!;
            var group = workflow.InstanceStepGroupOf(groupKey)!;
            var execution = (await new GroupExecutionRepository(writing).GetAsync(executionId))!;

            execution.CompleteStep(
                InstanceWorkflow.Keys.Resolve,
                new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), $"{groupKey}-state")),
                _actorId);
            execution.CompleteStep(InstanceWorkflow.Keys.Init, new InitReport(), _actorId);
            execution.CompleteStep(group.PlanningStep, new PlanReport(true, 0, 0, 1), _actorId);
            execution.CompletePolicyStep(
                InstanceWorkflow.Keys.Policy,
                new EvaluatePolicyReport(workflow.PolicyCheckpointsOf(groupKey, InstanceWorkflow.Keys.Policy), []),
                _actorId);
            execution.CompleteStep(
                group.ChangingStep, StepReport.EmptyFor(group.Steps.Single(step => step.Key == group.ChangingStep).Type)!, _actorId);

            await writing.SaveChangesAsync();
        }

        await using (var writing = _database.NewContext())
        {
            await new DecommissionInstanceCommandHandler(
                    new GroupExecutionRepository(writing),
                    new WorkflowRepository(writing),
                    new WorkloadInstanceRepository(writing),
                    new EnvironmentInstanceRepository(writing),
                    new ExecutionTargetRepository(writing),
                    new StateFileRepository(writing),
                    new NoObjects(),
                    new TestPrincipal(null))
                .Handle(new DecommissionInstanceCommand(executionId, InstanceWorkflow.Keys.Decommission), CancellationToken.None);

            await writing.SaveChangesAsync();
        }

        await AdvanceAsync(workflowId);
    }

    /// <summary>The scenario's placement leaves its slot.</summary>
    private async Task LeaveAsync(BuiltScenario scenario)
    {
        await using var writing = _database.NewContext();

        var placement = (await new WorkloadInstanceRepository(writing).GetAsync(scenario.Scenario.Placement.Id))!;
        placement.StartTerminating("moved elsewhere", _actorId);
        placement.CompleteTermination(_actorId);
        await writing.SaveChangesAsync();
    }

    /// <summary>A store that keeps nothing: these teardowns delete no kept state.</summary>
    private sealed class NoObjects : IStateObjectStore
    {
        public Task<string> PutAsync(Guid stateFileId, byte[] content, CancellationToken ct = default) =>
            throw new InvalidOperationException("Nothing is kept here.");

        public Task<byte[]?> GetAsync(string objectKey, CancellationToken ct = default) => Task.FromResult<byte[]?>(null);

        public Task DeleteAsync(string objectKey, CancellationToken ct = default) => Task.CompletedTask;
    }

    // ── Fixture ──

    private sealed record BuiltScenario(DeliveryScenario Scenario, BlueprintVersion BlueprintVersion);

    private static ValueReference Read(string written) =>
        ValueVocabulary.TryResolveConnectionReference(written, out var reference, out var error)
            ? reference
            : throw new InvalidOperationException(error);

    /// <summary>
    /// The shared scenario over a landing zone whose slots each build a namespace and generate a cluster
    /// target — built at both levels, with the placed component terminated unless the test needs it there.
    /// </summary>
    private async Task<BuiltScenario> SeedBuiltAsync(
        bool terminatePlacement = true,
        EnvironmentStage? stage = null)
    {
        var scenario = await DeliveryScenario.SeedAsync(_database, stage);
        var context = _database.Context;
        _actorId = scenario.ActorId;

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

        context.Blueprints.Add(blueprint);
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
            slots:
            [
                new SlotDefinition(scenario.SlotName, [SlotDimension.Parse("region=eu-west-1")]),
                new SlotDefinition("eu-north", [SlotDimension.Parse("region=eu-north-1")])
            ],
            declaredOutputs: null,
            inputValues: null,
            description: "builds its own clusters",
            publishedByUserId: scenario.ActorId);

        if (terminatePlacement)
        {
            scenario.Placement.StartTerminating("moved elsewhere", scenario.ActorId);
            scenario.Placement.CompleteTermination(scenario.ActorId);
        }

        await context.SaveChangesAsync();

        var built = new BuiltScenario(scenario, version);

        // Built as publishing builds it: the version's provision, the foundation, then the slot on it.
        var provision = await VersionProvisions.ProvisionAsync(_database, scenario.Environment.Id, published.Id);
        await BuildAsync(provision, "foundation", ClusterOutputs);
        await BuildAsync(provision, LevelKey(scenario.SlotName), """{"namespace":"orders-eu-west"}""");

        return built;
    }

    /// <summary>A second slot, realised and standing on the same foundation.</summary>
    private async Task AddLiveSlotAsync(BuiltScenario scenario, string slotName)
    {
        await using var writing = _database.NewContext();

        var environment = await writing.Environments
            .Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == scenario.Scenario.Environment.Id);

        var version = environment.EffectiveVersion!;
        var slot = version.FindSlot(slotName)!;
        var desired = EnvironmentDesiredState.For(version, slot);

        var instance = new SlotInstance(
            environment.ToRef(), slot.Name, desired, scenario.Scenario.OwnerId, scenario.Scenario.ActorId);
        instance.BindTargets(Hosting.On(scenario.Scenario.ExecutionTarget.ToRef()), scenario.Scenario.ActorId);

        writing.SlotInstances.Add(instance);
        await writing.SaveChangesAsync();
    }

    private async Task RecreateAsync(Guid instanceId)
    {
        await using var writing = _database.NewContext();

        await new RecreateEnvironmentInstanceCommandHandler(
                new EnvironmentInstanceRepository(writing),
                new EnvironmentRepository(writing),
                new BlueprintRepository(writing),
                Starter(writing),
                new TestPrincipal(_actorId),
                new TestOwnershipGuard())
            .Handle(new RecreateEnvironmentInstanceCommand(instanceId), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    private async Task RebuildAsync(BuiltScenario scenario)
    {
        await using var writing = _database.NewContext();

        await new RebuildEnvironmentCommandHandler(
                new EnvironmentInstanceRepository(writing),
                new EnvironmentRepository(writing),
                new BlueprintRepository(writing),
                Starter(writing),
                new TestPrincipal(_actorId),
                new TestOwnershipGuard())
            .Handle(new RebuildEnvironmentCommand(scenario.Scenario.Environment.Id), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    /// <summary>Recreates the scenario's slot, and reads the provision workflow it made.</summary>
    private async Task<ProvisionWorkflow> RecreatedAsync(BuiltScenario scenario)
    {
        await RecreateAsync(scenario.Scenario.SlotInstance.Id);

        await using var reading = _database.NewContext();

        return (ProvisionWorkflow)(await new WorkflowRepository(reading).GetLatestAsync(
            WorkflowType.Provision, scenario.Scenario.Environment.ToRef()))!;
    }

    /// <summary>
    /// Runs a provision group's steps as the worker would, records what its level published, and advances the workflow.
    /// </summary>
    private async Task BuildAsync(Guid workflowId, string groupKey, string outputs)
    {
        var executionId = (await GroupAsync(workflowId, groupKey)).Id;

        await using (var writing = _database.NewContext())
        {
            var workflow = (InstanceWorkflow)(await new WorkflowRepository(writing).GetAsync(workflowId))!;
            var group = workflow.InstanceStepGroupOf(groupKey)!;
            var execution = (await new GroupExecutionRepository(writing).GetAsync(executionId))!;

            execution.CompleteStep(
                InstanceWorkflow.Keys.Resolve,
                new ResolveConfigurationReport(null, new TerraformContext(new PlatformState(), $"{groupKey}-state")),
                _actorId);
            execution.CompleteStep(InstanceWorkflow.Keys.Init, new InitReport(), _actorId);
            execution.CompleteStep(group.PlanningStep, new PlanReport(true, 1, 0, 0), _actorId);
            execution.CompletePolicyStep(
                InstanceWorkflow.Keys.Policy,
                new EvaluatePolicyReport(workflow.PolicyCheckpointsOf(groupKey, InstanceWorkflow.Keys.Policy), []),
                _actorId);
            execution.CompleteStep(
                group.ChangingStep, StepReport.EmptyFor(group.Steps.Single(step => step.Key == group.ChangingStep).Type)!, _actorId);

            await writing.SaveChangesAsync();
        }

        await using (var writing = _database.NewContext())
        {
            await new RecordOutputsCommandHandler(
                    new GroupExecutionRepository(writing),
                    new WorkflowRepository(writing),
                    new WorkloadInstanceRepository(writing),
                    new EnvironmentInstanceRepository(writing),
                    new EnvironmentRepository(writing),
                    new BlueprintRepository(writing),
                    new ExecutionTargetRepository(writing),
                    DeliveryScenario.Inputs(writing),
                    new StepTranscriptRecorder(_transcripts.Store()),
                    new TestPrincipal(null))
                .Handle(new RecordOutputsCommand(executionId, InstanceWorkflow.Keys.Outputs, outputs), CancellationToken.None);

            await writing.SaveChangesAsync();
        }

        await AdvanceAsync(workflowId);
    }

    private async Task<SlotInstance> InstanceAsync(BuiltScenario scenario)
    {
        await using var reading = _database.NewContext();

        return (await new EnvironmentInstanceRepository(reading).GetAsync(scenario.Scenario.SlotInstance.Id))!;
    }

    /// <summary>Publishes the version in force again under a new tag, as a person publishing a change elsewhere does.</summary>
    private async Task<Guid> RepublishAsync(BuiltScenario scenario)
    {
        await using var writing = _database.NewContext();

        var environment = await writing.Environments
            .Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == scenario.Scenario.Environment.Id);

        var current = environment.EffectiveVersion!;

        var version = environment.PublishNewVersion(
            versionTag: $"{environment.Versions.Count + 1}.0.0",
            blueprintVersionRef: current.BlueprintVersionRef,
            targets: current.Targets,
            requiredCapabilities: null,
            allowsCrossTargetSlots: false,
            slots: [.. current.Slots.Select(slot => new SlotDefinition(slot.Name, slot.Dimensions))],
            declaredOutputs: [new EnvironmentOutput("ingressDomain", "\"example.com\"")],
            inputValues: null,
            description: "republished",
            publishedByUserId: _actorId);

        await writing.SaveChangesAsync();
        return version.Id;
    }
}
