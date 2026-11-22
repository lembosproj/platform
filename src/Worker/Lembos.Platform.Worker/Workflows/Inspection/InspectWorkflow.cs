using Lembos.Core.Execution;
using Temporalio.Common;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.Inspection;

internal static class InspectActivityOptions
{
    /// <summary>Reading the attempt and its version, and ending the steps the reading does not reach.</summary>
    /// <remarks>
    /// Retried for a few minutes, because nothing else ends these steps. If this bookkeeping gives up, its attempt
    /// stays running, and the level's next reading waits for it.
    /// </remarks>
    public static readonly ActivityOptions Bookkeeping = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(1),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 10, MaximumInterval = TimeSpan.FromMinutes(1) }
    };

    /// <summary>The fetch, the reading and its recording, on the fleet that would run the level.</summary>
    /// <remarks>
    /// Long enough to clone a large repository and send a chart's hundreds of values. Retried only a little, because
    /// the activity itself records what the source answers. A retry means the activity
    /// broke: the Orchestrator was unreachable or refused a part, or the worker died.
    /// </remarks>
    public static ActivityOptions Read(string taskQueue) => new()
    {
        TaskQueue = taskQueue,
        StartToCloseTimeout = TimeSpan.FromMinutes(10),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 3 }
    };
}

/// <summary>
/// Runs one attempt of an inspect: fetches a draft level's source on the fleet that would run it, reads what it
/// declares and records it in parts, the last of which imports it where an author asked (ADR018).
/// </summary>
/// <remarks>
/// One activity fetches, reads and records, because the fetch needs a credential, which must never be an activity's
/// argument or result. What was fetched lives only in that activity's scratch directory.
/// </remarks>
[Workflow]
public class InspectWorkflow
{
    [WorkflowRun]
    public async Task<string> RunAsync(InspectRequest request)
    {
        var context = await Workflow.ExecuteActivityAsync(
            (InspectRouting routing) => routing.RouteAsync(request),
            InspectActivityOptions.Bookkeeping);

        // Gone, or ended already: nothing holds a step to report on.
        if (context is null)
            return "The attempt is no longer running.";

        if (context.TaskQueue is not { } queue)
        {
            var why = context.Unread ?? InspectReasons.NotRead;

            List<PassedStep> passed = [.. context.Steps.Select(step => new PassedStep(step, why))];

            await Workflow.ExecuteActivityAsync(
                (WorkflowStepEndings endings) => endings.PassAsync(passed),
                InspectActivityOptions.Bookkeeping);

            return why;
        }

        try
        {
            await Workflow.ExecuteActivityAsync(
                (InspectActivities activities) => activities.ReadAsync(context),
                InspectActivityOptions.Read(queue));
        }
        catch (ActivityFailureException failure)
        {
            // Failed here rather than in the activity: one that failed its steps on the first transient error would
            // waste the retries that might have recorded the reading.
            var error = WorkflowStepRecorder.Describe(failure);

            await Workflow.ExecuteActivityAsync(
                (WorkflowStepEndings endings) => endings.FailAsync(context.Steps, error),
                InspectActivityOptions.Bookkeeping);
        }

        await Workflow.ExecuteActivityAsync(
            (WorkflowStepEndings endings) => endings.SettleAsync(
                context.Steps, InspectReasons.NotReached, InspectReasons.LeftRunning),
            InspectActivityOptions.Bookkeeping);

        return "Read.";
    }
}

/// <summary>What one attempt of an inspect reads, and where.</summary>
/// <param name="Level"><c>Foundation</c> or <c>Slot</c>; null for a workload's version.</param>
/// <param name="TaskQueue">The check queue of the fleet that applies the level; null when nothing is read.</param>
/// <param name="Unread">Why nothing is read: the version gone or published, or the level naming no source.</param>
public sealed record InspectContext(
    IReadOnlyList<WorkflowStep> Steps,
    Guid BlueprintVersionId,
    string? Level,
    string? TaskQueue,
    string? Unread = null)
{
    public WorkflowStep? Step(string stepKey) =>
        Steps.FirstOrDefault(step => step.GroupKey == InspectKeys.Read && step.StepKey == stepKey);
}
