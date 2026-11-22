using Lembos.Orchestrator.GraphQL.Client.Internal;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows;

public static class WorkflowStepActivityNames
{
    public const string PassSteps = "workflow-pass-steps";
    public const string FailSteps = "workflow-fail-steps";
    public const string FailFirstStep = "workflow-fail-first-step";
    public const string SettleSteps = "workflow-settle-steps";
}

/// <summary>
/// Ends the steps of a check, an inspect or an instance step group that its work does not reach or could not do.
/// </summary>
/// <remarks>
/// Served on the tool-neutral queue, because ending a step needs no fleet. An attempt ends only once all its steps have
/// ended, so a last sweep ends whatever is still open.
/// </remarks>
internal sealed class WorkflowStepEndings(IOrchestratorInternalClient orchestrator)
{
    /// <summary>Marks each step inactive with its reason, unless it has already ended.</summary>
    [Activity(WorkflowStepActivityNames.PassSteps)]
    public async Task PassAsync(IReadOnlyList<PassedStep> steps)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;
        var found = await orchestrator.FindStepsAsync([.. steps.Select(passed => passed.Step)], ct);

        foreach (var passed in steps)
        {
            if (found[passed.Step] is { } step && !step.IsEnded())
                await orchestrator.PassStepAsync(passed.Step, passed.Reason, ct);
        }
    }

    /// <summary>Fails each step its activity left open, with what stopped the activity.</summary>
    [Activity(WorkflowStepActivityNames.FailSteps)]
    public async Task FailAsync(IReadOnlyList<WorkflowStep> steps, string error)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;
        var found = await orchestrator.FindStepsAsync(steps, ct);

        foreach (var step in steps)
        {
            if (found[step] is { } state && !state.IsEnded())
                await orchestrator.FailStepAsync(step, error, ct);
        }
    }

    /// <summary>
    /// Fails the first step its activity left open, with what stopped the activity, unless one of the steps has already
    /// failed. The last sweep ends the steps after it as not reached.
    /// </summary>
    /// <remarks>
    /// For work whose steps run one after another, such as an instance step group's: a tool that failed on a step has
    /// already written why on that step, with what it printed.
    /// </remarks>
    [Activity(WorkflowStepActivityNames.FailFirstStep)]
    public async Task FailFirstAsync(IReadOnlyList<WorkflowStep> steps, string error)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;
        var found = await orchestrator.FindStepsAsync(steps, ct);

        if (steps.Any(step => found[step] is { Status: StepStatus.Failed }))
            return;

        if (steps.FirstOrDefault(step => found[step] is { } state && !state.IsEnded()) is { } open)
            await orchestrator.FailStepAsync(open, error, ct);
    }

    /// <summary>
    /// Ends whatever the work left open, so the attempt can end. A pending step ends inactive. A step left running or
    /// waiting ends failed.
    /// </summary>
    /// <param name="notReached">The reason written on a step that nothing reached.</param>
    /// <param name="leftRunning">The error written on a step left running: how its work stopped.</param>
    [Activity(WorkflowStepActivityNames.SettleSteps)]
    public async Task SettleAsync(IReadOnlyList<WorkflowStep> steps, string notReached, string leftRunning)
    {
        var ct = ActivityExecutionContext.Current.CancellationToken;
        var found = await orchestrator.FindStepsAsync(steps, ct);

        foreach (var step in steps)
        {
            switch (found[step])
            {
                case { Status: StepStatus.Pending }:
                    await orchestrator.PassStepAsync(step, notReached, ct);
                    break;

                case { Status: StepStatus.Running or StepStatus.Waiting }:
                    await orchestrator.FailStepAsync(step, leftRunning, ct);
                    break;
            }
        }
    }
}
