using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Automation;

internal sealed class WebhookRepository(OrchestratorDbContext context) : IWebhookRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Task<Webhook?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.Webhooks.FirstOrDefaultAsync(webhook => webhook.Id == id, ct);

    public async Task<IReadOnlyList<Webhook>> GetForGroupsAsync(IReadOnlyCollection<Guid> groupIds, CancellationToken ct = default) =>
        await context.Webhooks.Where(webhook => groupIds.Contains(webhook.OwnerId)).ToListAsync(ct);

    public void Add(Webhook webhook) => context.Webhooks.Add(webhook);

    public void Remove(Webhook webhook) => context.Webhooks.Remove(webhook);
}

internal sealed class WebhookDeliveryRepository(OrchestratorDbContext context) : IWebhookDeliveryRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Task<WebhookDelivery?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.WebhookDeliveries.FirstOrDefaultAsync(delivery => delivery.Id == id, ct);

    public async Task<IReadOnlyList<WebhookDelivery>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default) =>
        await context.WebhookDeliveries.Where(delivery => ids.Contains(delivery.Id)).ToListAsync(ct);

    public async Task<IReadOnlyCollection<Guid>> GetWebhooksOwedAsync(string eventId, CancellationToken ct = default) =>
        await context.WebhookDeliveries
            .Where(delivery => delivery.EventId == eventId)
            .Select(delivery => delivery.WebhookId)
            .ToListAsync(ct);

    public void Add(WebhookDelivery delivery) => context.WebhookDeliveries.Add(delivery);

    public void Remove(IEnumerable<WebhookDelivery> deliveries) => context.WebhookDeliveries.RemoveRange(deliveries);
}
