using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using StrawberryShake;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Workflows.Webhooks;

/// <summary>
/// Asks the Orchestrator which webhook deliveries are older than the log keeps, and has it remove them (ADR020).
/// </summary>
internal sealed class WebhookRetentionActivities(
    IOrchestratorInternalClient orchestrator,
    ILogger<WebhookRetentionActivities> logger)
{
    internal const string ListDue = "webhooks-retention-list-due";
    internal const string Remove = "webhooks-retention-remove";

    [Activity(ListDue)]
    public async Task<IReadOnlyList<Guid>> ListDueAsync(int take)
    {
        var result = await orchestrator.GetWebhookDeliveriesPastRetention.ExecuteAsync(
            take, ActivityExecutionContext.Current.CancellationToken);

        result.EnsureNoErrors();

        return [.. result.Data!.WebhookDeliveriesPastRetention];
    }

    /// <summary>Removes one batch and returns how many were removed.</summary>
    /// <remarks>
    /// A refusal is logged and counts as nothing removed, not retried. The Orchestrator refuses a batch only when a
    /// delivery in it is not due, which no retry changes, and a pass that removes nothing stops.
    /// </remarks>
    [Activity(Remove)]
    public async Task<int> RemoveAsync(IReadOnlyList<Guid> deliveries)
    {
        var result = await orchestrator.RemoveWebhookDeliveriesPastRetention.ExecuteAsync(
            [.. deliveries], ActivityExecutionContext.Current.CancellationToken);

        if (result.Refusals(data => data.RemoveWebhookDeliveriesPastRetention) is { Count: > 0 } errors)
        {
            logger.LogWarning(
                "Did not remove a batch of {Count} webhook deliveries: {Reason}", deliveries.Count, errors[0].Message);
            return 0;
        }

        return result.Data!.RemoveWebhookDeliveriesPastRetention.Count ?? 0;
    }
}
