using Lembos.Platform.Worker.Hosting.Sweeps;
using Temporalio.Client;
using Temporalio.Client.Schedules;
using Temporalio.Common;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.Webhooks;

/// <summary>
/// Removes webhook deliveries older than the log keeps (ADR020), a batch at a time through <see cref="SweepPass"/>.
/// </summary>
/// <remarks>
/// It is always scheduled, unlike the transcript and audit sweeps. The log's age is the platform's, not a setting a
/// deployment may turn off, because a group is told what the log shows.
/// </remarks>
[Workflow]
public class WebhookRetentionWorkflow
{
    /// <summary>A stable id, so two sweeps cannot overlap.</summary>
    public const string WorkflowId = "webhook-delivery-retention";

    internal const string ScheduleId = "webhook-delivery-retention";

    /// <summary>How many deliveries one batch asks for: the most the Orchestrator removes in one.</summary>
    private const int Batch = 200;

    /// <summary>How many batches one run of the schedule removes — ten thousand deliveries an hour at most.</summary>
    private const int MaxBatches = 50;

    private static readonly ActivityOptions Calls = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(2),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 5 }
    };

    internal static Sweep Sweep() =>
        new(ScheduleId, "webhook deliveries", Enabled: true, TimeSpan.FromHours(1),
            "older than the delivery log keeps are removed", taskQueue => ScheduleActionStartWorkflow.Create(
            (WebhookRetentionWorkflow workflow) => workflow.RunAsync(),
            new WorkflowOptions(id: WorkflowId, taskQueue: taskQueue)));

    [WorkflowRun]
    public Task<int> RunAsync() =>
        SweepPass.RunAsync(
            Batch,
            MaxBatches,
            take => Workflow.ExecuteActivityAsync(
                (WebhookRetentionActivities activities) => activities.ListDueAsync(take), Calls),
            due => Workflow.ExecuteActivityAsync(
                (WebhookRetentionActivities activities) => activities.RemoveAsync(due), Calls));
}
