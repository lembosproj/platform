using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using StrawberryShake;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.Retention;

/// <summary>
/// Asks the Orchestrator which drift checks retention no longer keeps, and has it remove them (ADR005).
/// </summary>
internal sealed class DriftCheckRetentionActivities(
    IOrchestratorInternalClient orchestrator,
    ILogger<DriftCheckRetentionActivities> logger)
{
    internal const string ListDue = "drift-check-retention-list-due";
    internal const string Remove = "drift-check-retention-remove";

    [Activity(ListDue)]
    public async Task<IReadOnlyList<Guid>> ListDueAsync(int take)
    {
        var result = await orchestrator.GetDriftChecksPastRetention.ExecuteAsync(
            take, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors();

        return [.. result.Data!.DriftChecksPastRetention];
    }

    /// <summary>Removes one batch and returns how many were removed.</summary>
    /// <remarks>
    /// A refusal is logged and counts as nothing removed. A pass that removes nothing stops, and the next run looks
    /// again.
    /// </remarks>
    [Activity(Remove)]
    public async Task<int> RemoveAsync(IReadOnlyList<Guid> checks)
    {
        var result = await orchestrator.ForgetDriftChecks.ExecuteAsync(
            new ForgetDriftChecksInput { WorkflowIds = [.. checks] },
            ActivityExecutionContext.Current.CancellationToken);

        if (result.Refusals(data => data.ForgetDriftChecks) is { Count: > 0 } errors)
        {
            logger.LogWarning("Did not remove a batch of {Count} drift checks: {Reason}", checks.Count, errors[0].Message);
            return 0;
        }

        return result.Data!.ForgetDriftChecks.Count ?? 0;
    }
}
