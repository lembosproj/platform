using Lembos.Platform.Worker.Hosting.Sweeps;
using Lembos.Platform.Worker.Workflows.Drift.Configuration;
using Temporalio.Client;
using Temporalio.Client.Schedules;
using Temporalio.Common;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.Drift;

/// <summary>Starts a drift check at each live placement that is due one (ADR005).</summary>
/// <remarks>
/// <see cref="SweepPass"/> bounds each run, so a first sweep over many placements spreads over several runs of its
/// schedule. It does not queue hundreds of checks behind the tools' slots at once.
/// </remarks>
[Workflow]
public class DriftSweepWorkflow
{
    /// <summary>A stable id, so two sweeps cannot overlap.</summary>
    public const string WorkflowId = "drift-sweep";

    internal const string ScheduleId = "drift-sweep";

    private const int Page = 25;

    /// <summary>How many pages one run goes through: at most a hundred checks per sweep interval.</summary>
    private const int MaxPages = 4;

    private static readonly ActivityOptions Calls = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(5),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 5 }
    };

    internal static Sweep Sweep(DriftSweepConfig config) =>
        new(ScheduleId, "live placements", config.IsEnabled, config.SweepInterval,
            $"last checked for drift over {config.Interval} ago are checked again", taskQueue =>
                ScheduleActionStartWorkflow.Create(
                    (DriftSweepWorkflow workflow) => workflow.RunAsync(),
                    new WorkflowOptions(id: WorkflowId, taskQueue: taskQueue)));

    [WorkflowRun]
    public Task<int> RunAsync() =>
        SweepPass.RunAsync(
            Page,
            MaxPages,
            take => Workflow.ExecuteActivityAsync(
                (DriftSweepActivities activities) => activities.ListDueAsync(take), Calls),
            due => Workflow.ExecuteActivityAsync(
                (DriftSweepActivities activities) => activities.StartAsync(due), Calls));
}
