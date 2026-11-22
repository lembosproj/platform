using Lembos.Platform.Worker.Hosting.Sweeps;
using Lembos.Platform.Worker.Workflows.Retention.Configuration;
using Temporalio.Client;
using Temporalio.Client.Schedules;
using Temporalio.Common;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.Retention;

/// <summary>
/// Removes step transcripts past the retention age (ADR013), a page at a time through <see cref="SweepPass"/>.
/// </summary>
[Workflow]
public class TranscriptRetentionWorkflow
{
    /// <summary>
    /// A stable id, so two sweeps cannot overlap. It keeps its word until the platform's words change together.
    /// </summary>
    public const string WorkflowId = "transcript-retention";

    internal const string ScheduleId = "transcript-retention";

    private const int Page = 25;

    private const int MaxPages = 40;

    private static readonly ActivityOptions Calls = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(5),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 5 }
    };

    internal static Sweep Sweep(TranscriptRetentionConfig config) =>
        new(ScheduleId, "step transcripts", config.IsEnabled, config.SweepInterval,
            $"kept longer than {config.Retention} are removed", taskQueue => ScheduleActionStartWorkflow.Create(
            (TranscriptRetentionWorkflow workflow) => workflow.RunAsync(),
            new WorkflowOptions(id: WorkflowId, taskQueue: taskQueue)));

    [WorkflowRun]
    public Task<int> RunAsync() =>
        SweepPass.RunAsync(
            Page,
            MaxPages,
            take => Workflow.ExecuteActivityAsync(
                (TranscriptRetentionActivities activities) => activities.ListDueAsync(take), Calls),
            due => Workflow.ExecuteActivityAsync(
                (TranscriptRetentionActivities activities) => activities.RemoveAsync(due), Calls));
}
