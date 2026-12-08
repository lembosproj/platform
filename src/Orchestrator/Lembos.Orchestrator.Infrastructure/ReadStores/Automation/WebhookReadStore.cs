using GreenDonut.Data;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Automation;

internal sealed class WebhookReadStore(OrchestratorDbContext context, TimeProvider clock) : IWebhookReadStore
{
    public async Task<IReadOnlyList<WebhookModel>> ListForGroupAsync(Guid groupId, CancellationToken ct = default) =>
        await MapAsync(
            await Webhooks().Where(webhook => webhook.OwnerId == groupId).OrderBy(webhook => webhook.Name).ToListAsync(ct),
            ct);

    public async Task<IReadOnlyList<WebhookModel>> ListBySigningKeysAsync(
        IReadOnlyList<Guid> signingKeyIds,
        CancellationToken ct = default) =>
        await MapAsync(await Webhooks().Where(webhook => signingKeyIds.Contains(webhook.SigningKeyId)).ToListAsync(ct), ct);

    public async Task<IReadOnlyDictionary<Guid, int>> CountForGroupsAsync(
        IReadOnlyList<Guid> groupIds,
        CancellationToken ct = default) =>
        await context.Webhooks.AsNoTracking()
            .Where(webhook => groupIds.Contains(webhook.OwnerId))
            .GroupBy(webhook => webhook.OwnerId)
            .Select(owned => new { GroupId = owned.Key, Count = owned.Count() })
            .ToDictionaryAsync(row => row.GroupId, row => row.Count, ct);

    public async Task<WebhookModel?> GetAsync(Guid id, CancellationToken ct = default) =>
        (await MapAsync(await Webhooks().Where(webhook => webhook.Id == id).ToListAsync(ct), ct)).SingleOrDefault();

    public async Task<PagedResult<WebhookDeliveryModel>> ListDeliveriesAsync(
        Guid webhookId,
        DateTimeOffset since,
        int page,
        int pageSize,
        CancellationToken ct = default)
    {
        var (safePage, safeSize, skip) = ReadStoreMapping.Normalize(page, pageSize);
        var query = Deliveries(webhookId, since);

        var total = await query.CountAsync(ct);
        var items = await query
            .Skip(skip)
            .Take(safeSize)
            .Select(delivery => MapDelivery(delivery))
            .ToListAsync(ct);

        return new PagedResult<WebhookDeliveryModel>(items, safePage, safeSize, total);
    }

    public async Task<Page<WebhookDeliveryModel>> ListDeliveriesPageAsync(
        Guid webhookId,
        DateTimeOffset since,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Deliveries(webhookId, since).ReadPageAsync(paging, ct);
        return page.MapItems(paging, MapDelivery);
    }

    /// <summary>A webhook's deliveries owed since <paramref name="since"/>: newest first, ending on the id.</summary>
    private IQueryable<WebhookDelivery> Deliveries(Guid webhookId, DateTimeOffset since) =>
        context.WebhookDeliveries.AsNoTracking()
            .Where(delivery => delivery.WebhookId == webhookId && delivery.CreatedAt >= since)
            .OrderByDescending(delivery => delivery.CreatedAt)
            .ThenByDescending(delivery => delivery.Id);

    private static WebhookDeliveryModel MapDelivery(WebhookDelivery delivery) => new(
        delivery.Id,
        delivery.WebhookId,
        delivery.EventId,
        delivery.EventType,
        delivery.SubjectType,
        delivery.SubjectId,
        delivery.Status.ToString(),
        delivery.Attempts,
        delivery.LastStatusCode,
        delivery.LastError,
        delivery.CreatedAt,
        delivery.SentAt);

    public async Task<WebhookRequestModel?> GetDeliveryRequestAsync(Guid deliveryId, CancellationToken ct = default) =>
        await context.WebhookDeliveries.AsNoTracking()
            .Where(delivery => delivery.Id == deliveryId && delivery.Status != WebhookDeliveryStatus.Sent)
            .Join(
                context.Webhooks.AsNoTracking(),
                delivery => delivery.WebhookId,
                webhook => webhook.Id,
                (delivery, webhook) => new WebhookRequestModel(webhook.Id, webhook.Url, delivery.EventId, delivery.Body))
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<Guid>> ListDeliveriesOwedBeforeAsync(
        DateTimeOffset cutoff,
        int take,
        CancellationToken ct = default) =>
        await context.WebhookDeliveries.AsNoTracking()
            .Where(delivery => delivery.CreatedAt < cutoff)
            .OrderBy(delivery => delivery.CreatedAt)
            .Select(delivery => delivery.Id)
            .Take(take)
            .ToListAsync(ct);

    private IQueryable<Webhook> Webhooks() =>
        context.Webhooks.AsNoTracking()
            .Include(webhook => webhook.CreatedBy)
            .Include(webhook => webhook.LastModifiedBy);

    /// <summary>
    /// The webhooks with their signing keys' facts (when each was made, and whether the one before still signs), and
    /// the names of what they are narrowed to.
    /// </summary>
    private async Task<IReadOnlyList<WebhookModel>> MapAsync(IReadOnlyList<Webhook> webhooks, CancellationToken ct)
    {
        var keyIds = webhooks.Select(webhook => webhook.SigningKeyId).ToList();
        var keys = await context.Credentials.AsNoTracking()
            .OfType<SigningKeyCredential>()
            .Where(key => keyIds.Contains(key.Id))
            .ToDictionaryAsync(key => key.Id, ct);
        var names = await NamesAsync(webhooks, ct);
        var now = clock.GetUtcNow();

        IReadOnlyList<WebhookNarrowingDto> Named(IEnumerable<EntityRef> picked) =>
        [
            .. picked
                .Select(reference => new WebhookNarrowingDto(reference.Type, reference.Id, names.GetValueOrDefault(reference)))
                .OrderBy(narrowing => narrowing.Name is null)
                .ThenBy(narrowing => narrowing.Name, StringComparer.Ordinal)
        ];

        return
        [
            .. webhooks.Select(webhook =>
            {
                var key = keys.GetValueOrDefault(webhook.SigningKeyId);

                return new WebhookModel(
                    webhook.Id,
                    webhook.OwnerId,
                    webhook.Name,
                    webhook.Url,
                    [.. webhook.EventTypes],
                    webhook.IncludeSubgroups,
                    Named(webhook.EnvironmentIds.Select(id => EntityRef.To(DeliveryEntityTypes.Environment, id))),
                    Named(webhook.SubjectIds),
                    webhook.IsPaused,
                    webhook.Connection.ToString(),
                    webhook.ConnectedAt,
                    webhook.ConnectionMessage,
                    webhook.LastDeliveredAt,
                    webhook.SigningKeyId,
                    (key?.Origin as PortalOrigin)?.RotatedAt,
                    key?.Retiring is { } retiring && retiring.SignsAt(now) ? retiring.Until : null,
                    ReadStoreMapping.ToAudit(webhook));
            })
        ];
    }

    private async Task<IReadOnlyDictionary<EntityRef, string>> NamesAsync(IReadOnlyList<Webhook> webhooks, CancellationToken ct)
    {
        var environmentIds = webhooks.SelectMany(webhook => webhook.EnvironmentIds).Distinct().ToList();
        var componentIds = Picked(CatalogEntityTypes.Component);
        var resourceIds = Picked(CatalogEntityTypes.Resource);
        var names = new Dictionary<EntityRef, string>();

        if (environmentIds.Count > 0)
        {
            foreach (var environment in await context.Environments.AsNoTracking()
                         .Where(environment => environmentIds.Contains(environment.Id))
                         .Select(environment => new { environment.Id, Name = environment.Name.Namespace + "/" + environment.Name.Name })
                         .ToListAsync(ct))
            {
                names[EntityRef.To(DeliveryEntityTypes.Environment, environment.Id)] = environment.Name;
            }
        }

        if (componentIds.Count > 0)
        {
            foreach (var component in await context.Components.AsNoTracking()
                         .Where(component => componentIds.Contains(component.Id))
                         .Select(component => new { component.Id, Name = component.Name.Namespace + "/" + component.Name.Name })
                         .ToListAsync(ct))
            {
                names[EntityRef.To(CatalogEntityTypes.Component, component.Id)] = component.Name;
            }
        }

        if (resourceIds.Count > 0)
        {
            foreach (var resource in await context.Resources.AsNoTracking()
                         .Where(resource => resourceIds.Contains(resource.Id))
                         .Select(resource => new { resource.Id, Name = resource.Name.Namespace + "/" + resource.Name.Name })
                         .ToListAsync(ct))
            {
                names[EntityRef.To(CatalogEntityTypes.Resource, resource.Id)] = resource.Name;
            }
        }

        return names;

        List<Guid> Picked(string type) =>
            [.. webhooks.SelectMany(webhook => webhook.SubjectIds).Where(subject => subject.Type == type).Select(subject => subject.Id).Distinct()];
    }
}
