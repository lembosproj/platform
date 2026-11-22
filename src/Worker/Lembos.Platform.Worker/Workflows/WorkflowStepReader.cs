using Lembos.Orchestrator.GraphQL.Client.Internal;
using StrawberryShake;

namespace Lembos.Platform.Worker.Workflows;

/// <summary>
/// Reads the status of the steps of a workflow the Orchestrator laid out, so a worker changes only a step that has not
/// ended (<see cref="WorkflowStepRecorder"/>).
/// </summary>
internal static class WorkflowStepReader
{
    /// <summary>The step as the Orchestrator holds it now; null when its attempt or its step is gone.</summary>
    public static async Task<IGetWorkflowAttempt_WorkflowAttempt_Executions_Steps?> FindStepAsync(
        this IOrchestratorInternalClient orchestrator,
        WorkflowStep step,
        CancellationToken ct) =>
        (await orchestrator.FindStepsAsync([step], ct))[step];

    /// <summary>Each step as the Orchestrator holds it now, one call per attempt; null for one that is gone.</summary>
    public static async Task<IReadOnlyDictionary<WorkflowStep, IGetWorkflowAttempt_WorkflowAttempt_Executions_Steps?>> FindStepsAsync(
        this IOrchestratorInternalClient orchestrator,
        IReadOnlyList<WorkflowStep> steps,
        CancellationToken ct)
    {
        Dictionary<WorkflowStep, IGetWorkflowAttempt_WorkflowAttempt_Executions_Steps?> found = [];

        foreach (var attempt in steps.GroupBy(step => (step.WorkflowId, step.Attempt)))
        {
            var read = await orchestrator.GetWorkflowAttempt.ExecuteAsync(attempt.Key.WorkflowId, attempt.Key.Attempt, ct);
            read.EnsureNoErrors();

            var executions = read.Data?.WorkflowAttempt?.Executions ?? [];

            foreach (var step in attempt)
            {
                found[step] = executions.FirstOrDefault(execution => execution.Id == step.GroupExecutionId)?
                    .Steps.FirstOrDefault(candidate => candidate.StepKey == step.StepKey);
            }
        }

        return found;
    }

    public static bool IsEnded(this IGetWorkflowAttempt_WorkflowAttempt_Executions_Steps step) => step.Status.IsEnded();

    public static bool IsEnded(this StepStatus status) =>
        status is not (StepStatus.Pending or StepStatus.Running or StepStatus.Waiting);

    /// <summary>Whether the steps after one with this status may run: it did its work, or nothing needed it.</summary>
    public static bool HasPassed(this StepStatus status) =>
        status is StepStatus.Succeeded or StepStatus.Skipped or StepStatus.Inactive;
}
