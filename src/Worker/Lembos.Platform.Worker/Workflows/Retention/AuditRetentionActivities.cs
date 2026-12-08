using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using StrawberryShake;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.Retention;

/// <summary>
/// Asks the Orchestrator which audit entries are past the retention age, and has it remove them (ADR003).
/// </summary>
internal sealed class AuditRetentionActivities(
    IOrchestratorInternalClient orchestrator,
    ILogger<AuditRetentionActivities> logger)
{
    internal const string ListDue = "audit-retention-list-due";
    internal const string Remove = "audit-retention-remove";

    [Activity(ListDue)]
    public async Task<IReadOnlyList<Guid>> ListDueAsync(int take)
    {
        var result = await orchestrator.GetAuditEntriesPastRetention.ExecuteAsync(
            take, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors();

        return [.. result.Data!.AuditEntriesPastRetention];
    }

    /// <summary>Removes one batch and returns how many were removed.</summary>
    /// <remarks>
    /// A refusal is logged and counts as nothing removed, not retried. The Orchestrator refuses a batch only when an
    /// entry in it is not due, which no retry changes, and a pass that removes nothing stops.
    /// </remarks>
    [Activity(Remove)]
    public async Task<int> RemoveAsync(IReadOnlyList<Guid> entries)
    {
        var result = await orchestrator.RemoveAuditEntriesPastRetention.ExecuteAsync(
            new RemoveAuditEntriesPastRetentionInput { EntryIds = [.. entries] },
            ActivityExecutionContext.Current.CancellationToken);

        if (result.Refusals(data => data.RemoveAuditEntriesPastRetention) is { Count: > 0 } errors)
        {
            logger.LogWarning(
                "Did not remove a batch of {Count} audit entries: {Reason}", entries.Count, errors[0].Message);
            return 0;
        }

        return result.Data!.RemoveAuditEntriesPastRetention.Count ?? 0;
    }
}
