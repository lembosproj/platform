using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;
using BlueprintVersionAvailability = Lembos.Core.Infrastructure.BlueprintVersionAvailability;

namespace Lembos.Platform.Worker.Workflows.Checks;

/// <summary>
/// Reads the outcome of a step that an earlier run of its activity already ended. The workflow decides the steps after
/// it from that outcome.
/// </summary>
internal static class CheckStepOutcomeReader
{
    /// <summary>
    /// The step's outcome when an earlier run of its activity already ended it, or when the step is gone. Null while
    /// its work is still to be done.
    /// </summary>
    public static async Task<CheckStepOutcome?> EndedAsync(
        this IOrchestratorInternalClient orchestrator,
        WorkflowStep step,
        CancellationToken ct)
    {
        var found = await orchestrator.FindStepAsync(step, ct);

        return found is not null && !found.IsEnded() ? null : OutcomeOf(found);
    }

    /// <summary>A step's outcome as its activity would have returned it. A null step is gone.</summary>
    public static CheckStepOutcome OutcomeOf(IGetWorkflowAttempt_WorkflowAttempt_Executions_Steps? step) => step switch
    {
        null => new CheckStepOutcome(Inactive: ConnectionCheckReasons.CheckGone, Gone: true),
        { Status: StepStatus.Failed } => CheckStepOutcome.Failure,
        { Status: StepStatus.Inactive or StepStatus.Skipped } => new CheckStepOutcome(Inactive: step.Reason),
        { Report: IFetchedArtifactFields found } => new CheckStepOutcome(Found: new ArtifactProbeResult(
            Enum.Parse<BlueprintVersionAvailability>(found.Availability.ToString()), found.Message, found.Digest)),
        _ => CheckStepOutcome.Done
    };
}
