using Lembos.Platform.Worker.Hosting.Sweeps;
using Temporalio.Client;
using Temporalio.Client.Schedules;
using Temporalio.Common;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.Retention;

/// <summary>
/// Removes the drift checks that retention no longer keeps (ADR005), a batch at a time through <see cref="SweepPass"/>.
/// </summary>
/// <remarks>
/// It is registered whatever the drift interval. The rule applies to the checks a person starts as it does to the
/// sweep's, and a run with nothing to remove is one query.
/// </remarks>
[Workflow]
public class DriftCheckRetentionWorkflow
{
    /// <summary>A stable id, so two sweeps cannot overlap.</summary>
    public const string WorkflowId = "drift-check-retention";

    internal const string ScheduleId = "drift-check-retention";

    /// <summary>
    /// Hourly, as often as the drift sweep looks, so a placement's history stays a few checks long.
    /// </summary>
    internal static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>How many checks one batch removes: the most one page lists.</summary>
    private const int Batch = 25;

    /// <summary>How many batches one run removes — a thousand checks an hour at most.</summary>
    private const int MaxBatches = 40;

    private static readonly ActivityOptions Calls = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(2),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 5 }
    };

    internal static Sweep Sweep() =>
        new(ScheduleId, "drift checks", Enabled: true, Interval,
            "past an instance's latest three, that told nobody of drift, are removed", taskQueue =>
                ScheduleActionStartWorkflow.Create(
                    (DriftCheckRetentionWorkflow workflow) => workflow.RunAsync(),
                    new WorkflowOptions(id: WorkflowId, taskQueue: taskQueue)));

    [WorkflowRun]
    public Task<int> RunAsync() =>
        SweepPass.RunAsync(
            Batch,
            MaxBatches,
            take => Workflow.ExecuteActivityAsync(
                (DriftCheckRetentionActivities activities) => activities.ListDueAsync(take), Calls),
            due => Workflow.ExecuteActivityAsync(
                (DriftCheckRetentionActivities activities) => activities.RemoveAsync(due), Calls));
}
