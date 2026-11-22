using Lembos.Core.Execution;
using Temporalio.Common;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.DirectorySync;

/// <summary>
/// The work left after a directory member's sign-in made their account: the Orchestrator's record of them, and a read
/// of the directory for their roles (ADR010).
/// </summary>
/// <remarks>
/// Identity's trigger starts it, committed with the account (ADR007), so a sign-in that failed halfway cannot skip
/// either half. The record comes first because the person is already signed in, and the Portal knows them by it.
/// </remarks>
[Workflow]
public class DirectoryArrivalWorkflow
{
    private static readonly ActivityOptions Write = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(1),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 5 }
    };

    [WorkflowRun]
    public async Task RunAsync(DirectoryArrivalRequest request)
    {
        await Workflow.ExecuteActivityAsync(
            (DirectoryArrivalActivities activities) => activities.RegisterArrivalAsync(request), Write);

        await Workflow.ExecuteActivityAsync(
            (DirectoryArrivalActivities activities) => activities.RequestReadAsync(), Write);
    }
}
