using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using StrawberryShake;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.Retention;

public sealed record TranscriptStep(Guid GroupExecutionId, string StepKey);

/// <summary>
/// Asks the Orchestrator which transcripts are past the retention age, and has it remove them (ADR013).
/// </summary>
/// <remarks>The Orchestrator deletes the files, so this worker carries no storage credential.</remarks>
internal sealed class TranscriptRetentionActivities(
    IOrchestratorInternalClient orchestrator,
    ILogger<TranscriptRetentionActivities> logger)
{
    internal const string ListDue = "transcript-retention-list-due";
    internal const string Remove = "transcript-retention-remove";

    [Activity(ListDue)]
    public async Task<IReadOnlyList<TranscriptStep>> ListDueAsync(int take)
    {
        var result = await orchestrator.GetStepTranscriptsPastRetention.ExecuteAsync(
            take, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors();

        return
        [
            .. result.Data!.StepTranscriptsPastRetention.Select(step =>
                new TranscriptStep(step.GroupExecutionId, step.StepKey))
        ];
    }

    /// <summary>Removes each step's transcript and returns how many were removed.</summary>
    /// <remarks>
    /// One refusal does not stop the rest. A step that ran again since the listing is no longer due, and the
    /// Orchestrator refuses it. The count leaves refusals out, so the sweep stops once a page removes nothing.
    /// </remarks>
    [Activity(Remove)]
    public async Task<int> RemoveAsync(IReadOnlyList<TranscriptStep> steps)
    {
        var removed = 0;

        foreach (var step in steps)
        {
            var result = await orchestrator.RemoveStepTranscript.ExecuteAsync(
                new RemoveStepTranscriptInput { GroupExecutionId = step.GroupExecutionId, StepKey = step.StepKey },
                ActivityExecutionContext.Current.CancellationToken);

            if (result.Refusals(data => data.RemoveStepTranscript) is { Count: > 0 } errors)
            {
                logger.LogWarning(
                    "Did not remove the transcript of step {StepKey} of group execution {GroupExecutionId}: {Reason}",
                    step.StepKey, step.GroupExecutionId, errors[0].Message);
                continue;
            }

            removed++;
        }

        return removed;
    }
}
