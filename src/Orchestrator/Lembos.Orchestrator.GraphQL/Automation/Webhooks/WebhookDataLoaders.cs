using DispatchR;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Webhooks;

internal static class WebhookDataLoaders
{
    /// <summary>
    /// Sent as a query, not read from the store, because the count needs reach to each group, as the list does.
    /// </summary>
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, int>> GetWebhookCountByGroupIdAsync(
        IReadOnlyList<Guid> keys,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<CountGroupWebhooksQuery, IReadOnlyDictionary<Guid, int>>(
            new CountGroupWebhooksQuery(keys), cancellationToken);

    /// <summary>Sent as a query for the same reason: only a caller who reaches its group may read a webhook.</summary>
    [DataLoader]
    internal static async Task<IReadOnlyDictionary<Guid, WebhookModel>> GetWebhookBySigningKeyIdAsync(
        IReadOnlyList<Guid> keys,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWebhooksBySigningKeyQuery, IReadOnlyDictionary<Guid, WebhookModel>>(
            new GetWebhooksBySigningKeyQuery(keys), cancellationToken);
}
