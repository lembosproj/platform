using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using StrawberryShake;
using Temporalio.Activities;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.InstanceStepGroups;

/// <summary>
/// Stops an instance step group a person cancelled while a step ran, and marks it cancelled once nothing runs it
/// (ADR012).
/// </summary>
/// <remarks>
/// <b>Started by the cancel through the trigger table</b>, and only when a step was running. The Orchestrator cancels a
/// group at rest at once. The trigger shares a partition with the group's halves, so it never arrives before the half
/// it has to stop.
/// <para>
/// It cancels the halves and waits for them to close (<see cref="TemporalWorkflowCancellation"/>). Marking the group
/// cancelled afterwards covers every case where nothing else did: a cancel that reached a half between two activities,
/// or a worker that died. The Orchestrator ignores the mark for a group that already ended.
/// </para>
/// </remarks>
[Workflow]
public class InstanceStepGroupCancelWorkflow
{
    [WorkflowRun]
    public async Task<string> RunAsync(InstanceStepGroupRequest request)
    {
        var stopped = await Workflow.ExecuteActivityAsync(
            (InstanceStepGroupCancelling cancelling) => cancelling.StopAsync(request),
            InstanceStepGroupActivityOptions.Stop);

        return stopped switch
        {
            null => StepReasons.Ended,
            0 => "Nothing was running it. It is cancelled.",
            _ => "Stopped. It is cancelled."
        };
    }
}

/// <summary>
/// Stops an instance step group's halves and marks the group cancelled. It runs on the tool-neutral queue, beside the
/// halves' own workflows, because stopping them needs no fleet.
/// </summary>
internal sealed class InstanceStepGroupCancelling(
    IOrchestratorInternalClient orchestrator, IWorkflowCancellation workflows)
{
    /// <remarks>
    /// One activity, so the group is never marked cancelled while a half still runs. When it runs again, it finds the
    /// halves closed and marks the group again, which the Orchestrator ignores once the group ended.
    /// </remarks>
    /// <returns>How many halves were running and had to be stopped; null when the group is gone.</returns>
    [Activity(InstanceStepGroupActivityNames.Cancel)]
    public async Task<int?> StopAsync(InstanceStepGroupRequest request)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;

        // The halves are named by the group's key, which only the group knows.
        if (await orchestrator.ReadInstanceStepGroupAsync(request, ct) is not { } group)
            return null;

        var stopped = await ToolStepRecorder.HeartbeatingAsync(() => workflows.CancelAndWaitAsync(
            [
                PlatformWorkflows.InstanceStepGroupPlanWorkflowId(request.WorkflowId, request.Attempt, group.GroupKey),
                PlatformWorkflows.InstanceStepGroupApplyWorkflowId(request.WorkflowId, request.Attempt, group.GroupKey)
            ],
            ct));

        var cancelled = await orchestrator.MarkGroupCancelled.ExecuteAsync(
            new MarkGroupCancelledInput { GroupExecutionId = request.GroupExecutionId }, ct);

        cancelled.EnsureNoErrors(data => data.MarkGroupCancelled);

        return stopped;
    }
}
