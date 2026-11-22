using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Webhooks.Events;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Automation.Webhooks;

// ── What the Worker sends (ADR020) ──

/// <summary>One request to a webhook's endpoint, ready to sign and send.</summary>
/// <param name="Url">
/// Where it goes: the webhook's URL as it is now. The request's outcome is also recorded against this URL.
/// </param>
/// <param name="EventId">The event's id — the <c>webhook-id</c> it is signed and sent under.</param>
/// <param name="Body">The CloudEvent, as JSON: the request's whole body, exactly as it is signed.</param>
public sealed record WebhookRequestModel(Guid WebhookId, string Url, string EventId, string Body);

/// <summary>
/// What sending one delivery needs, or null when nothing is owed: it was sent already, or it or its webhook no longer
/// exists.
/// </summary>
[RequiresPermission(InternalPermissionNames.Webhooks.Send)]
public sealed record GetWebhookDeliveryRequestQuery(Guid Id) : IQuery<GetWebhookDeliveryRequestQuery, WebhookRequestModel?>;

internal sealed class GetWebhookDeliveryRequestQueryHandler(IWebhookReadStore store)
    : IRequestHandler<GetWebhookDeliveryRequestQuery, ValueTask<WebhookRequestModel?>>
{
    public async ValueTask<WebhookRequestModel?> Handle(GetWebhookDeliveryRequestQuery request, CancellationToken cancellationToken) =>
        await store.GetDeliveryRequestAsync(request.Id, cancellationToken);
}

/// <summary>How sending a delivery went. Once it is sent, reporting again changes nothing.</summary>
/// <param name="Outcome">A <c>WebhookDeliveryStatus</c>: <c>Sent</c> or <c>Failed</c>.</param>
/// <param name="StatusCode">What the endpoint answered with; null where it never answered.</param>
/// <param name="Error">Why it failed, in words a person can act on.</param>
[RequiresPermission(InternalPermissionNames.Webhooks.Send)]
public sealed record RecordWebhookDeliveryCommand(
    Guid Id,
    string Outcome,
    int? StatusCode = null,
    string? Error = null) : ICommand<RecordWebhookDeliveryCommand>;

internal sealed class RecordWebhookDeliveryCommandHandler(
    IWebhookDeliveryRepository deliveries,
    IWebhookRepository webhooks,
    TimeProvider clock) : IRequestHandler<RecordWebhookDeliveryCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordWebhookDeliveryCommand request, CancellationToken cancellationToken)
    {
        var outcome = RequestMapping.ToEnum<WebhookDeliveryStatus>(request.Outcome, "outcome");

        // Removed with its webhook meanwhile: there is nothing left to record, and the Worker reads that as done.
        if (await deliveries.GetAsync(request.Id, cancellationToken) is not { } delivery)
            return request.Id;

        var at = clock.GetUtcNow();
        delivery.Record(outcome, request.StatusCode, request.Error, at);

        if (delivery.Status == WebhookDeliveryStatus.Sent && await webhooks.GetAsync(delivery.WebhookId, cancellationToken) is { } webhook)
            webhook.RecordDelivered(delivery.SentAt ?? at);

        return delivery.Id;
    }
}

/// <summary>
/// The test event to send a webhook now, under a new id each time; null when the webhook no longer exists.
/// </summary>
/// <remarks>
/// It is built here rather than by the sender, so the test is written the same way as every other event: the same
/// envelope, the same source, a schema in the catalog. A receiver then checks it the way it will check the rest.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Webhooks.Send)]
public sealed record GetWebhookVerificationRequestQuery(Guid WebhookId)
    : IQuery<GetWebhookVerificationRequestQuery, WebhookRequestModel?>;

internal sealed class GetWebhookVerificationRequestQueryHandler(
    IWebhookReader webhooks,
    IGroupReader groups,
    WebhookSourceConfiguration source,
    TimeProvider clock) : IRequestHandler<GetWebhookVerificationRequestQuery, ValueTask<WebhookRequestModel?>>
{
    public async ValueTask<WebhookRequestModel?> Handle(GetWebhookVerificationRequestQuery request, CancellationToken cancellationToken)
    {
        if (await webhooks.GetAsync(request.WebhookId, cancellationToken) is not { } webhook)
            return null;

        var group = await groups.GetAsync(webhook.OwnerId, cancellationToken);
        var eventId = Guid.CreateVersion7().ToString("N");
        var data = new WebhookVerificationV1(
            new WebhookEntityV1(AutomationEntityTypes.Webhook, webhook.Id, webhook.Name),
            new WebhookGroupV1(webhook.OwnerId, group?.Name ?? "a group"),
            "Lembos is checking this endpoint: answer with any 2xx to connect the webhook.");

        var body = WebhookEnvelopeWriter.Write(
            eventId, WebhookEventCatalog.Of(WebhookEventTypes.Verification), source.RequireOrigin(),
            $"{AutomationEntityTypes.Webhook}/{webhook.Id}", clock.GetUtcNow(), data);

        return new WebhookRequestModel(webhook.Id, webhook.Url, eventId, body);
    }
}

/// <summary>
/// Connects a webhook whose endpoint accepted its test event at <paramref name="Url"/>. Nothing changes where the URL
/// has changed since the test was sent.
/// </summary>
[RequiresPermission(InternalPermissionNames.Webhooks.Send)]
public sealed record ConnectWebhookCommand(Guid Id, string Url) : ICommand<ConnectWebhookCommand>;

internal sealed class ConnectWebhookCommandHandler(IWebhookRepository repository, TimeProvider clock)
    : IRequestHandler<ConnectWebhookCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(ConnectWebhookCommand request, CancellationToken cancellationToken)
    {
        // Removed meanwhile: nothing is waiting for the answer, and the Worker reads that as done.
        if (await repository.GetAsync(request.Id, cancellationToken) is not { } webhook)
            return request.Id;

        webhook.ConnectByAnswer(request.Url, clock.GetUtcNow());
        return webhook.Id;
    }
}

/// <summary>Records why a webhook's endpoint at <paramref name="Url"/> did not accept its test event.</summary>
/// <param name="Reason">What a person can act on: the status it answered with, or why nothing answered.</param>
[RequiresPermission(InternalPermissionNames.Webhooks.Send)]
public sealed record RecordWebhookVerificationFailureCommand(Guid Id, string Url, string Reason)
    : ICommand<RecordWebhookVerificationFailureCommand>;

internal sealed class RecordWebhookVerificationFailureCommandHandler(IWebhookRepository repository)
    : IRequestHandler<RecordWebhookVerificationFailureCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RecordWebhookVerificationFailureCommand request, CancellationToken cancellationToken)
    {
        if (await repository.GetAsync(request.Id, cancellationToken) is not { } webhook)
            return request.Id;

        webhook.RecordVerificationFailure(request.Url, request.Reason);
        return webhook.Id;
    }
}

// ── Retention ──

/// <summary>
/// The deliveries older than the log keeps them, oldest first. The Worker's sweep removes these next.
/// </summary>
/// <remarks>The domain sets the age (<see cref="WebhookDelivery.KeptFor"/>), so a caller cannot shorten it.</remarks>
[RequiresPermission(InternalPermissionNames.Retention.WebhookDeliveries)]
public sealed record ListWebhookDeliveriesPastRetentionQuery(int Take = ListWebhookDeliveriesPastRetentionQuery.MaxBatch)
    : IQuery<ListWebhookDeliveriesPastRetentionQuery, IReadOnlyList<Guid>>
{
    /// <summary>The most deliveries one batch removes: a few hundred rows by key is one short transaction.</summary>
    public const int MaxBatch = 200;
}

internal sealed class ListWebhookDeliveriesPastRetentionQueryHandler(IWebhookReadStore store, TimeProvider clock)
    : IRequestHandler<ListWebhookDeliveriesPastRetentionQuery, ValueTask<IReadOnlyList<Guid>>>
{
    public async ValueTask<IReadOnlyList<Guid>> Handle(
        ListWebhookDeliveriesPastRetentionQuery request,
        CancellationToken cancellationToken) =>
        await store.ListDeliveriesOwedBeforeAsync(
            clock.GetUtcNow() - WebhookDelivery.KeptFor,
            Math.Clamp(request.Take, 1, ListWebhookDeliveriesPastRetentionQuery.MaxBatch),
            cancellationToken);
}

/// <summary>Removes a batch of deliveries older than the log keeps them. Returns how many it removed.</summary>
/// <remarks>
/// Idempotent by state: deliveries already removed are not found, and a batch that finds none removes nothing. That is
/// what a sweep finds when it is retried after its commit. The whole batch is refused where any delivery found is not
/// yet due; each delivery decides that for itself. Nothing is written to the audit trail: the log is the record of what
/// was sent, and it is kept for its age and no longer.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Retention.WebhookDeliveries)]
public sealed record RemoveWebhookDeliveriesPastRetentionCommand(IReadOnlyList<Guid> DeliveryIds)
    : ICommand<RemoveWebhookDeliveriesPastRetentionCommand, int>;

internal sealed class RemoveWebhookDeliveriesPastRetentionCommandHandler(IWebhookDeliveryRepository deliveries, TimeProvider clock)
    : IRequestHandler<RemoveWebhookDeliveriesPastRetentionCommand, ValueTask<int>>
{
    public async ValueTask<int> Handle(RemoveWebhookDeliveriesPastRetentionCommand request, CancellationToken cancellationToken)
    {
        var batch = await deliveries.GetByIdsAsync(request.DeliveryIds, cancellationToken);
        var now = clock.GetUtcNow();

        if (batch.FirstOrDefault(delivery => !delivery.IsPastRetention(now)) is { } kept)
        {
            throw new OrchestratorDomainException(
                $"A delivery owed at {kept.CreatedAt:u} is not past the {WebhookDelivery.KeptFor.TotalDays:0} days the log keeps.");
        }

        deliveries.Remove(batch);
        return batch.Count;
    }
}
