using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Workflows;
using Lembos.Platform.Worker.Workflows.InstanceStepGroups;
using Temporalio.Testing;
using static Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups.InstanceStepGroupAnswers;

namespace Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups;

/// <summary>
/// That a person's cancel stops an instance step group's halves before the group is marked cancelled (ADR012).
/// </summary>
/// <remarks>
/// Marked first, the group would read cancelled while its tool still ran and wrote state; never marked, a cancel that
/// reached a half between two activities would leave its steps open, and its attempt with them.
/// </remarks>
[TestClass]
public sealed class InstanceStepGroupCancelTests
{
    private static readonly InstanceStepGroupRequest Request = new(Guid.CreateVersion7(), 3, Guid.CreateVersion7());

    /// <summary>
    /// Stands in for Temporal: says which workflows it was asked to stop, and what the Orchestrator had been sent by then.
    /// </summary>
    private sealed class Halves(OrchestratorStandIn orchestrator, int running) : IWorkflowCancellation
    {
        public List<string> Stopped { get; } = [];

        public IReadOnlyList<string> SentBeforeStopping { get; private set; } = [];

        public Task<int> CancelAndWaitAsync(IReadOnlyList<string> workflowIds, CancellationToken ct)
        {
            Stopped.AddRange(workflowIds);
            SentBeforeStopping = orchestrator.Operations;

            return Task.FromResult(running);
        }
    }

    private static OrchestratorStandIn Holding() =>
        new OrchestratorStandIn().Answer(
            nameof(IOrchestratorInternalClient.GetInstanceStepGroup),
            () => new GetInstanceStepGroupResult(Attempt(
                Request, Steps(BlueprintToolType.Terraform, (StepKeys.Resolve, StepStatus.Succeeded), (StepKeys.Init, StepStatus.Running)))));

    // Why: the halves are Temporal workflows named by the group's own key, which only the group knows. Named any other
    // way, the cancel would stop nothing, and the tool would run on in a group that reads cancelled.
    [TestMethod]
    public async Task TheCancel_StopsBothHalves_ThenMarksTheGroupCancelled()
    {
        var orchestrator = Holding();
        var halves = new Halves(orchestrator, running: 1);

        var stopped = await new ActivityEnvironment().RunAsync(() =>
            new InstanceStepGroupCancelling(orchestrator.Client, halves).StopAsync(Request));

        Assert.AreEqual(1, stopped);
        Assert.AreSequenceEqual(
            [
                PlatformWorkflows.InstanceStepGroupPlanWorkflowId(Request.WorkflowId, Request.Attempt, GroupKey),
                PlatformWorkflows.InstanceStepGroupApplyWorkflowId(Request.WorkflowId, Request.Attempt, GroupKey)
            ],
            halves.Stopped);

        Assert.IsFalse(halves.SentBeforeStopping.Contains(nameof(IOrchestratorInternalClient.MarkGroupCancelled)));

        var marked = orchestrator.Sent<MarkGroupCancelledInput>(nameof(IOrchestratorInternalClient.MarkGroupCancelled));

        Assert.HasCount(1, marked);
        Assert.AreEqual(Request.GroupExecutionId, marked[0].GroupExecutionId);
        Assert.IsNull(marked[0].StepKey, "No step is named: the half that stopped its tool already ended that step.");
    }

    // Why: a cancel that finds no half running — one that reached the group between two activities — still has to end
    // the group's open steps, or its attempt never ends.
    [TestMethod]
    public async Task ACancelWithNothingRunning_StillMarksTheGroupCancelled()
    {
        var orchestrator = Holding();

        var stopped = await new ActivityEnvironment().RunAsync(() =>
            new InstanceStepGroupCancelling(orchestrator.Client, new Halves(orchestrator, running: 0))
                .StopAsync(Request));

        Assert.AreEqual(0, stopped);
        Assert.HasCount(1, orchestrator.Sent<MarkGroupCancelledInput>(nameof(IOrchestratorInternalClient.MarkGroupCancelled)));
    }

    // Why: a group that is gone has no key to name its halves by, and nothing to mark; asked anyway, the Orchestrator
    // refuses, and the cancel would spend its retries on it.
    [TestMethod]
    public async Task AGroupNoLongerThere_IsNeitherStoppedNorMarked()
    {
        var orchestrator = new OrchestratorStandIn();
        var halves = new Halves(orchestrator, running: 0);

        var stopped = await new ActivityEnvironment().RunAsync(() =>
            new InstanceStepGroupCancelling(orchestrator.Client, halves).StopAsync(Request));

        Assert.IsNull(stopped);
        Assert.IsEmpty(halves.Stopped);
        Assert.IsEmpty(orchestrator.Sent<MarkGroupCancelledInput>(nameof(IOrchestratorInternalClient.MarkGroupCancelled)));
    }
}
