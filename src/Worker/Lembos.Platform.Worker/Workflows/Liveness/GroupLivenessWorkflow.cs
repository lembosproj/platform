using Lembos.Platform.Worker.Hosting.Sweeps;
using Lembos.Platform.Worker.Workflows.Liveness.Configuration;
using Temporalio.Client;
using Temporalio.Client.Schedules;
using Temporalio.Common;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.Liveness;

/// <summary>
/// Settles the quiet group executions with a step running that no workflow runs (ADR012), a page at a time through
/// <see cref="SweepPass"/>.
/// </summary>
[Workflow]
public class GroupLivenessWorkflow
{
    /// <summary>
    /// A stable id, so two sweeps cannot overlap. It keeps its word until the platform's words change together.
    /// </summary>
    public const string WorkflowId = "group-liveness";

    internal const string ScheduleId = "group-liveness";

    /// <summary>How many groups one page asks for. Each takes up to three describes.</summary>
    private const int Page = 50;

    private const int MaxPages = 20;

    private static readonly ActivityOptions Calls = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(5),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 5 }
    };

    internal static Sweep Sweep(LivenessConfig config) =>
        new(ScheduleId, "quiet group executions", config.IsEnabled, config.SweepInterval,
            $"unwritten for {config.QuietFor} are checked against their workflows", taskQueue =>
                ScheduleActionStartWorkflow.Create(
                    (GroupLivenessWorkflow workflow) => workflow.RunAsync(),
                    new WorkflowOptions(id: WorkflowId, taskQueue: taskQueue)));

    [WorkflowRun]
    public Task<int> RunAsync() =>
        SweepPass.RunAsync(
            Page,
            MaxPages,
            take => Workflow.ExecuteActivityAsync(
                (GroupLivenessActivities activities) => activities.ListQuietAsync(take), Calls),
            quiet => Workflow.ExecuteActivityAsync(
                (GroupLivenessActivities activities) => activities.SettleAsync(quiet), Calls));
}
