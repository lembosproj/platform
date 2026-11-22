using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;

/// <summary>
/// Reads <see cref="Webhook"/> without the means to change it. Issuing its signing key reads through it, and so does
/// the list of webhooks on an environment's, a component's or a resource's page.
/// </summary>
public interface IWebhookReader
{
    Task<Webhook?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Every webhook of these groups: a subject's owner and the groups above it.</summary>
    Task<IReadOnlyList<Webhook>> GetForGroupsAsync(IReadOnlyCollection<Guid> groupIds, CancellationToken ct = default);
}

public interface IWebhookRepository : IRepository<Webhook>, IWebhookReader
{
    void Add(Webhook webhook);

    void Remove(Webhook webhook);
}

public interface IWebhookDeliveryRepository : IRepository<WebhookDelivery>
{
    Task<WebhookDelivery?> GetAsync(Guid id, CancellationToken ct = default);

    Task<IReadOnlyList<WebhookDelivery>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

    /// <summary>The webhooks already owed this event, so that publishing it again owes nothing twice.</summary>
    Task<IReadOnlyCollection<Guid>> GetWebhooksOwedAsync(string eventId, CancellationToken ct = default);

    void Add(WebhookDelivery delivery);

    void Remove(IEnumerable<WebhookDelivery> deliveries);
}
