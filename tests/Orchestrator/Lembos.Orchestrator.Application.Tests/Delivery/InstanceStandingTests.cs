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
