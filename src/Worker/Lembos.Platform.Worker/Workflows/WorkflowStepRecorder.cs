using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using StrawberryShake;

namespace Lembos.Platform.Worker.Workflows;

/// <summary>
/// The changes a worker makes to the steps of a workflow the Orchestrator laid out. Each is made only on a step read
/// just before as not yet ended (<see cref="WorkflowStepReader"/>).
/// </summary>
/// <remarks>
/// Read before every change, because the activities run at least once and an ended step refuses to change again
/// (ADR012). An activity run again after it recorded finds its step ended and does nothing.
/// </remarks>
internal static class WorkflowStepRecorder
{
    /// <summary>The longest error a step stores. A tool's message can be longer.</summary>
    private const int MaxError = 4000;

    /// <summary>The step as a recording command names it, to be completed with what the command records.</summary>
    public static WorkflowStepRefInput Ref(this WorkflowStep step) =>
        new() { GroupExecutionId = step.GroupExecutionId, StepKey = step.StepKey };

    public static async Task StartStepAsync(this IOrchestratorInternalClient orchestrator, WorkflowStep step, CancellationToken ct)
    {
        var started = await orchestrator.StartWorkflowStep.ExecuteAsync(
            new StartWorkflowStepInput { GroupExecutionId = step.GroupExecutionId, StepKey = step.StepKey }, ct);
        started.EnsureNoErrors(data => data.StartWorkflowStep);
    }

    /// <summary>Marks a step inactive, with the reason nothing applied to it when it was reached.</summary>
    public static async Task PassStepAsync(
        this IOrchestratorInternalClient orchestrator,
        WorkflowStep step,
        string reason,
        CancellationToken ct)
    {
        var passed = await orchestrator.MarkWorkflowStepInactive.ExecuteAsync(
            new MarkWorkflowStepInactiveInput
            {
                GroupExecutionId = step.GroupExecutionId,
                StepKey = step.StepKey,
                Reason = reason
            },
            ct);
        passed.EnsureNoErrors(data => data.MarkWorkflowStepInactive);
    }

    public static async Task FailStepAsync(
        this IOrchestratorInternalClient orchestrator,
        WorkflowStep step,
        string error,
        CancellationToken ct)
    {
        var failed = await orchestrator.FailWorkflowStep.ExecuteAsync(
            new FailWorkflowStepInput
            {
                GroupExecutionId = step.GroupExecutionId,
                StepKey = step.StepKey,
                Error = error.Length > MaxError ? error[..MaxError] : error
            },
            ct);
        failed.EnsureNoErrors(data => data.FailWorkflowStep);
    }

    /// <summary>
    /// The error of a step whose activity has used all its retries. It is the innermost message, which is the
    /// activity's own, because Temporal's wrapper says only that an activity failed.
    /// </summary>
    public static string Describe(Exception error)
    {
        var innermost = error;

        while (innermost.InnerException is { } inner)
            innermost = inner;

        return innermost.Message;
    }
}
