using DispatchR;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Automation.Webhooks;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Webhooks;

/// <summary>A group's webhooks, what they were sent, and the event catalog they choose from (ADR020).</summary>
[QueryType]
public static partial class WebhookQueries
{
    [Operation<ListGroupWebhooksQuery>]
    public static async Task<IReadOnlyList<WebhookModel>> GetGroupWebhooksAsync(
        Guid groupId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListGroupWebhooksQuery, IReadOnlyList<WebhookModel>>(
            new ListGroupWebhooksQuery(groupId), cancellationToken);

    [Operation<GetWebhookByIdQuery>]
    public static async Task<WebhookModel?> GetWebhookAsync(Guid id, IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWebhookByIdQuery, WebhookModel?>(new GetWebhookByIdQuery(id), cancellationToken);

    [Operation<ListWebhookDeliveriesQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    public static async Task<CollectionSegment<WebhookDeliveryModel>> GetWebhookDeliveriesAsync(
        Guid webhookId,
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListWebhookDeliveriesQuery, PagedResult<WebhookDeliveryModel>>(
            new ListWebhookDeliveriesQuery(webhookId, page, pageSize), cancellationToken);

        return result.ToSegment();
    }

    /// <param name="entityType"><c>environment</c>, <c>component</c> or <c>resource</c>.</param>
    [Operation<ListWebhooksForEntityQuery>]
    public static async Task<IReadOnlyList<EntityWebhookModel>> GetWebhooksForAsync(
        string entityType,
        Guid entityId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListWebhooksForEntityQuery, IReadOnlyList<EntityWebhookModel>>(
            new ListWebhooksForEntityQuery(entityType, entityId), cancellationToken);

    [PortalOnly]
    [Operation<ListWebhookCoveredGroupsQuery>]
    public static async Task<IReadOnlyList<Guid>> GetWebhookCoveredGroupIdsAsync(
        Guid groupId,
        bool includeSubgroups,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListWebhookCoveredGroupsQuery, IReadOnlyList<Guid>>(
            new ListWebhookCoveredGroupsQuery(groupId, includeSubgroups), cancellationToken);

    [Operation<ListWebhookEventTypesQuery>]
    public static async Task<IReadOnlyList<WebhookEventTypeModel>> GetWebhookEventTypesAsync(
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListWebhookEventTypesQuery, IReadOnlyList<WebhookEventTypeModel>>(
            new ListWebhookEventTypesQuery(), cancellationToken);

    // ── What the sender reads ──

    [Operation<GetWebhookDeliveryRequestQuery>]
    public static async Task<WebhookRequestModel?> GetWebhookDeliveryRequestAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWebhookDeliveryRequestQuery, WebhookRequestModel?>(
            new GetWebhookDeliveryRequestQuery(id), cancellationToken);

    [Operation<GetWebhookVerificationRequestQuery>]
    public static async Task<WebhookRequestModel?> GetWebhookVerificationRequestAsync(
        Guid webhookId,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWebhookVerificationRequestQuery, WebhookRequestModel?>(
            new GetWebhookVerificationRequestQuery(webhookId), cancellationToken);

    [Operation<ListWebhookDeliveriesPastRetentionQuery>]
    public static async Task<IReadOnlyList<Guid>> GetWebhookDeliveriesPastRetentionAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int take = ListWebhookDeliveriesPastRetentionQuery.MaxBatch) =>
        await mediator.SendAsync<ListWebhookDeliveriesPastRetentionQuery, IReadOnlyList<Guid>>(
            new ListWebhookDeliveriesPastRetentionQuery(take), cancellationToken);
}
