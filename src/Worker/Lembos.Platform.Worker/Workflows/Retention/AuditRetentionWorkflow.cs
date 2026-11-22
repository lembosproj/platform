using Lembos.Platform.Worker.Hosting.Sweeps;
using Lembos.Platform.Worker.Workflows.Retention.Configuration;
using Temporalio.Client;
using Temporalio.Client.Schedules;
using Temporalio.Common;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.Retention;

/// <summary>
/// Removes audit entries past the retention age (ADR003), a batch at a time through <see cref="SweepPass"/>.
/// </summary>
/// <remarks>
/// A batch is one short transaction in the Orchestrator. So a year's backlog is removed in many small deletes over
/// several runs of the schedule, and no single delete holds the table for long.
/// </remarks>
[Workflow]
public class AuditRetentionWorkflow
{
    /// <summary>A stable id, so two sweeps cannot overlap.</summary>
    public const string WorkflowId = "audit-retention";

    internal const string ScheduleId = "audit-retention";

    /// <summary>How many entries one batch asks for: the most the Orchestrator removes in one.</summary>
    private const int Batch = 200;

    /// <summary>How many batches one run of the schedule removes — ten thousand entries an hour at most.</summary>
    private const int MaxBatches = 50;

    private static readonly ActivityOptions Calls = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(2),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 5 }
    };

    internal static Sweep Sweep(AuditRetentionConfig config) =>
        new(ScheduleId, "audit entries", config.IsEnabled, config.SweepInterval,
            $"kept longer than {config.Retention} are removed", taskQueue => ScheduleActionStartWorkflow.Create(
            (AuditRetentionWorkflow workflow) => workflow.RunAsync(),
            new WorkflowOptions(id: WorkflowId, taskQueue: taskQueue)));

    [WorkflowRun]
    public Task<int> RunAsync() =>
        SweepPass.RunAsync(
            Batch,
            MaxBatches,
            take => Workflow.ExecuteActivityAsync(
                (AuditRetentionActivities activities) => activities.ListDueAsync(take), Calls),
            due => Workflow.ExecuteActivityAsync(
                (AuditRetentionActivities activities) => activities.RemoveAsync(due), Calls));
}
