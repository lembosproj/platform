using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>What a page says stands at a placement, worked out once for every page.</summary>
[TestClass]
public class InstanceStandingTests
{
    private static ResourceInstanceModel Instance(
        InstanceLifecycle lifecycle, bool drifted = false, bool outOfDate = false, bool unobserved = false) =>
        new(Guid.CreateVersion7(), "Resource", Guid.CreateVersion7(), Guid.CreateVersion7(), "default", lifecycle,
            new DesiredStateDto(Guid.CreateVersion7()), new ObservedStateDto("Healthy"), drifted, unobserved,
            IsHealthy: true, null, null, null, Guid.CreateVersion7(),
            new AuditDto(DateTimeOffset.UtcNow, null, null, null, 0), null, [], IsOutOfDate: outOfDate);

    private static GroupExecutionSummaryDto Work(
        WorkflowType type, bool reached = true, bool ended = false, StepStatus? endedAs = null, bool changeStarted = false) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), type, 1, "ordering/orders-db", "Resource", Guid.CreateVersion7(),
            null, null, null, null, "default", null, ended ? endedAs ?? StepStatus.Succeeded : StepStatus.Running,
            reached ? DateTimeOffset.UtcNow : null, ended ? DateTimeOffset.UtcNow : null, null, changeStarted);

    private static FoundationInstanceModel Foundation(InstanceLifecycle lifecycle) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), "northwind/sandbox", lifecycle,
            null!, null!, IsOutOfDate: false, IsLive: lifecycle == InstanceLifecycle.Live, null, null, null,
            Guid.CreateVersion7(), new AuditDto(DateTimeOffset.UtcNow, null, null, null, 0), null, []);

    // Why: a rebuild of the sandbox failed at apply after making 31 resources, and the foundation read "Nothing stands
    // yet" though part of the landing zone stood. A build that stopped after it began to apply leaves something.
    [TestMethod]
    public void ABuildThatStoppedAfterItsApplyStarted_LeavesItPartlyBuilt_WithItsRun()
    {
        var failed = Work(WorkflowType.Provision, ended: true, endedAs: StepStatus.Failed, changeStarted: true);

        var foundation = InstanceStandings.Of(Foundation(InstanceLifecycle.Pending), failed);
        var placement = InstanceStandings.Of(Instance(InstanceLifecycle.Pending), failed with { WorkflowType = WorkflowType.Release });

        Assert.AreEqual(StandingStatus.PartlyBuilt, foundation.Status);
        Assert.AreEqual(failed.WorkflowId, foundation.Work?.WorkflowId);
        Assert.AreEqual(StandingStatus.PartlyBuilt, placement.Status);
    }

    // Why: a build that failed at plan, or was cancelled before it applied, changed nothing; calling it partly built
    // would send a reader looking for resources that were never made.
    [TestMethod]
    public void ABuildThatStoppedBeforeItsApply_LeavesItNotBuilt()
    {
        var failedAtPlan = Work(WorkflowType.Provision, ended: true, endedAs: StepStatus.Failed);

        Assert.AreEqual(StandingStatus.NotBuilt, InstanceStandings.Of(Foundation(InstanceLifecycle.Pending), failedAtPlan).Status);
        Assert.AreEqual(StandingStatus.NotBuilt, InstanceStandings.Of(Foundation(InstanceLifecycle.Pending), null).Status);
    }

    // Why: a level's teardown is a drain or a teardown of the environment; while one holds the slot or foundation it is
    // being torn down, and a level that stands as asked is current.
    [TestMethod]
    public void AnEnvironmentLevel_ReadsAsAPlacementDoes()
    {
        Assert.AreEqual(StandingStatus.TearingDown,
            InstanceStandings.Of(Foundation(InstanceLifecycle.Live), Work(WorkflowType.Drain)).Status);
        Assert.AreEqual(StandingStatus.Creating,
            InstanceStandings.Of(Foundation(InstanceLifecycle.TornDown), Work(WorkflowType.Provision)).Status);
        Assert.AreEqual(StandingStatus.TornDown, InstanceStandings.Of(Foundation(InstanceLifecycle.TornDown), null).Status);
        Assert.AreEqual(StandingStatus.Current, InstanceStandings.Of(Foundation(InstanceLifecycle.Live), null).Status);
    }

    // Why: a torn-down placement read as "no drift" in green beside its Terminated chip, as though it stood as asked.
    [TestMethod]
    public void ATornDownPlacement_IsTornDown_NotCurrent()
    {
        var standing = InstanceStandings.Of(Instance(InstanceLifecycle.TornDown), Work(WorkflowType.Teardown, ended: true));

        Assert.AreEqual(StandingStatus.TornDown, standing.Status);
        Assert.IsNull(standing.Work);
    }

    // Why: while a release built orders-db again, its placement still read as torn down, and nothing led to the run.
    [TestMethod]
    [DataRow(InstanceLifecycle.TornDown)]
    [DataRow(InstanceLifecycle.Pending)]
    public void APlacementBeingBuilt_WhereNothingStands_IsCreating_WithItsRun(InstanceLifecycle lifecycle)
    {
        var release = Work(WorkflowType.Release);

        var standing = InstanceStandings.Of(Instance(lifecycle), release);

        Assert.AreEqual(StandingStatus.Creating, standing.Status);
        Assert.AreEqual(release.WorkflowId, standing.Work?.WorkflowId);
    }

    [TestMethod]
    public void APlacementThatStands_IsUpdating_ByARelease_AndCheckedByADriftCheck()
    {
        Assert.AreEqual(StandingStatus.Updating, InstanceStandings.Of(Instance(InstanceLifecycle.Live), Work(WorkflowType.Release)).Status);
        Assert.AreEqual(StandingStatus.Checking, InstanceStandings.Of(Instance(InstanceLifecycle.Live), Work(WorkflowType.DriftCheck)).Status);
    }

    [TestMethod]
    public void ATeardownWaitingToStart_IsTearingDown_WithTheTeardown()
    {
        var waiting = Work(WorkflowType.Teardown, reached: false);

        var standing = InstanceStandings.Of(Instance(InstanceLifecycle.TearingDown), waiting);

        Assert.AreEqual(StandingStatus.TearingDown, standing.Status);
        Assert.AreEqual(waiting.Id, standing.Work?.Id);
    }

    // Why: a teardown that failed left the instance going away with one action, Keep, and finishing it took Keep and a
    // new teardown with a new approval. Said as stopped, with its run, the instance offers to tear it down again.
    [TestMethod]
    public void ATeardownThatEndedShort_IsStopped_WithItsRun()
    {
        var failed = Work(WorkflowType.Teardown, ended: true);

        var standing = InstanceStandings.Of(Instance(InstanceLifecycle.TearingDown), failed);

        Assert.AreEqual(StandingStatus.TeardownStopped, standing.Status);
        Assert.AreEqual(failed.WorkflowId, standing.Work?.WorkflowId);
    }

    // Why: work queued behind another holds nothing yet, so it must not be said to be building the placement.
    [TestMethod]
    public void WorkNotReachedYet_DoesNotHoldThePlacement()
    {
        var standing = InstanceStandings.Of(Instance(InstanceLifecycle.Live), Work(WorkflowType.Release, reached: false));

        Assert.AreEqual(StandingStatus.Current, standing.Status);
        Assert.IsNull(standing.Work);
    }

    [TestMethod]
    public void APlacementThatStands_IsDrifted_OutOfDate_Unobserved_OrCurrent_InThatOrder()
    {
        Assert.AreEqual(StandingStatus.Drifted,
            InstanceStandings.Of(Instance(InstanceLifecycle.Live, drifted: true, outOfDate: true), null).Status);
        Assert.AreEqual(StandingStatus.OutOfDate,
            InstanceStandings.Of(Instance(InstanceLifecycle.Live, outOfDate: true, unobserved: true), null).Status);
        Assert.AreEqual(StandingStatus.Unobserved,
            InstanceStandings.Of(Instance(InstanceLifecycle.Live, unobserved: true), null).Status);
        Assert.AreEqual(StandingStatus.Current, InstanceStandings.Of(Instance(InstanceLifecycle.Live), null).Status);
        Assert.AreEqual(StandingStatus.NotBuilt, InstanceStandings.Of(Instance(InstanceLifecycle.Pending, unobserved: true), null).Status);
    }
}
