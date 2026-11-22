using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Workflows.Liveness;
using Lembos.ServiceDefaults.Temporal;
using Temporalio.Converters;

namespace Lembos.Platform.Worker.Tests.Workflows.Liveness;

/// <summary>
/// What the liveness sweep does about a quiet group execution, given what Temporal says of the workflows that may run
/// it (ADR012).
/// </summary>
[TestClass]
public class GroupLivenessCheckTests
{
    // Why: an apply takes as long as it takes, and a quiet record is not a stuck one. Any workflow still open is the
    // whole answer, whichever half it is.
    [TestMethod]
    [DataRow(WorkflowState.Running, WorkflowState.NotFound, WorkflowState.NotFound)]
    [DataRow(WorkflowState.Closed, WorkflowState.Running, WorkflowState.NotFound)]
    [DataRow(WorkflowState.Closed, WorkflowState.Closed, WorkflowState.Running)]
    public void AnOpenWorkflow_LeavesTheGroupAlone(WorkflowState plan, WorkflowState apply, WorkflowState cancel) =>
        Assert.AreEqual(LivenessVerdict.LeaveAlone, GroupLivenessCheck.Decide([plan, apply, cancel]));

    // Why: a step running with nothing open is the case the sweep exists for — a history purged, a workflow terminated,
    // one that closed without reporting — and both closed and not found say it. Left alone, the group would hold its
    // instance for ever, and nothing else could act there.
    [TestMethod]
    [DataRow(WorkflowState.Closed, WorkflowState.Closed, WorkflowState.Closed)]
    [DataRow(WorkflowState.NotFound, WorkflowState.NotFound, WorkflowState.NotFound)]
    [DataRow(WorkflowState.Closed, WorkflowState.NotFound, WorkflowState.NotFound)]
    public void NothingRunningAGroupWithAStepRunning_SettlesIt(
        WorkflowState plan, WorkflowState apply, WorkflowState cancel) =>
        Assert.AreEqual(LivenessVerdict.Settle, GroupLivenessCheck.Decide([plan, apply, cancel]));

    // Why: a check and an inspect are each one workflow per attempt, so its one answer is the whole answer.
    [TestMethod]
    public void AGroupRunByOneWorkflow_IsDecidedByThatWorkflow()
    {
        Assert.AreEqual(LivenessVerdict.LeaveAlone, GroupLivenessCheck.Decide([WorkflowState.Running]));
        Assert.AreEqual(LivenessVerdict.Settle, GroupLivenessCheck.Decide([WorkflowState.Closed]));
    }

    // Why: what the list activity hands back crosses Temporal as JSON, and the settle activity reads the group's type
    // and token from it. A type read back as another would describe the wrong workflows, and a token lost would let the
    // Orchestrator settle a group that moved since it was listed.
    [TestMethod]
    public void AQuietGroup_SurvivesThePayloadConverter()
    {
        var converter = TemporalPayloads.DataConverter.PayloadConverter;
        var quiet = new QuietGroup(
            Guid.CreateVersion7(), Guid.CreateVersion7(), 2, "enter-prod/eu", StepGroupType.Release, 7);

        Assert.AreEqual(quiet, converter.ToValue<QuietGroup>(converter.ToPayload(quiet)));
    }
}
