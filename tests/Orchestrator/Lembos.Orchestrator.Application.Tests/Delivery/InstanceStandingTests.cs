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

    private static GroupExecutionSummaryDto Work(WorkflowType type, bool reached = true, bool ended = false) =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), type, 1, "ordering/orders-db", "Resource", Guid.CreateVersion7(),
            null, null, null, null, "default", null, ended ? StepStatus.Succeeded : StepStatus.Running,
            reached ? DateTimeOffset.UtcNow : null, ended ? DateTimeOffset.UtcNow : null, null);

    // Why: a torn-down placement read as "no drift" in green beside its Terminated chip, as though it stood as asked.
    [TestMethod]
    public void ATornDownPlacement_IsTornDown_NotCurrent()
    {
        var standing = InstanceStandings.Of(Instance(InstanceLifecycle.Terminated), Work(WorkflowType.Teardown, ended: true));

        Assert.AreEqual(StandingState.TornDown, standing.State);
        Assert.IsNull(standing.Work);
    }

    // Why: while a release built orders-db again, its placement still read as torn down, and nothing led to the run.
    [TestMethod]
    [DataRow(InstanceLifecycle.Terminated)]
    [DataRow(InstanceLifecycle.Pending)]
    public void APlacementBeingBuilt_WhereNothingStands_IsCreating_WithItsRun(InstanceLifecycle lifecycle)
    {
        var release = Work(WorkflowType.Release);

        var standing = InstanceStandings.Of(Instance(lifecycle), release);

        Assert.AreEqual(StandingState.Creating, standing.State);
        Assert.AreEqual(release.WorkflowId, standing.Work?.WorkflowId);
    }

    [TestMethod]
    public void APlacementThatStands_IsUpdating_ByARelease_AndCheckedByADriftCheck()
    {
        Assert.AreEqual(StandingState.Updating, InstanceStandings.Of(Instance(InstanceLifecycle.Live), Work(WorkflowType.Release)).State);
        Assert.AreEqual(StandingState.Checking, InstanceStandings.Of(Instance(InstanceLifecycle.Live), Work(WorkflowType.DriftCheck)).State);
    }

    [TestMethod]
    public void ATeardownWaitingToStart_IsTearingDown_WithTheTeardown()
    {
        var waiting = Work(WorkflowType.Teardown, reached: false);

        var standing = InstanceStandings.Of(Instance(InstanceLifecycle.Terminating), waiting);

        Assert.AreEqual(StandingState.TearingDown, standing.State);
        Assert.AreEqual(waiting.Id, standing.Work?.Id);
    }

    // Why: a teardown that failed left the instance going away with one action, Keep, and finishing it took Keep and a
    // new teardown with a new approval. Said as stopped, with its run, the instance offers to tear it down again.
    [TestMethod]
    public void ATeardownThatEndedShort_IsStopped_WithItsRun()
    {
        var failed = Work(WorkflowType.Teardown, ended: true);

        var standing = InstanceStandings.Of(Instance(InstanceLifecycle.Terminating), failed);

        Assert.AreEqual(StandingState.TeardownStopped, standing.State);
        Assert.AreEqual(failed.WorkflowId, standing.Work?.WorkflowId);
    }

    // Why: work queued behind another holds nothing yet, so it must not be said to be building the placement.
    [TestMethod]
    public void WorkNotReachedYet_DoesNotHoldThePlacement()
    {
        var standing = InstanceStandings.Of(Instance(InstanceLifecycle.Live), Work(WorkflowType.Release, reached: false));

        Assert.AreEqual(StandingState.Current, standing.State);
        Assert.IsNull(standing.Work);
    }

    [TestMethod]
    public void APlacementThatStands_IsDrifted_OutOfDate_Unobserved_OrCurrent_InThatOrder()
    {
        Assert.AreEqual(StandingState.Drifted,
            InstanceStandings.Of(Instance(InstanceLifecycle.Live, drifted: true, outOfDate: true), null).State);
        Assert.AreEqual(StandingState.OutOfDate,
            InstanceStandings.Of(Instance(InstanceLifecycle.Live, outOfDate: true, unobserved: true), null).State);
        Assert.AreEqual(StandingState.Unobserved,
            InstanceStandings.Of(Instance(InstanceLifecycle.Live, unobserved: true), null).State);
        Assert.AreEqual(StandingState.Current, InstanceStandings.Of(Instance(InstanceLifecycle.Live), null).State);
        Assert.AreEqual(StandingState.NotBuilt, InstanceStandings.Of(Instance(InstanceLifecycle.Pending, unobserved: true), null).State);
    }
}
