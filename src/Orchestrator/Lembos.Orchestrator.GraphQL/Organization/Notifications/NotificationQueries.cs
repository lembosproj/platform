using DispatchR;
using GreenDonut.Data;
using HotChocolate.Types.Pagination;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.GraphQL.Common;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Organization.Notifications;

/// <summary>The caller's inbox (ADR019). Every field answers for the caller alone.</summary>
[QueryType]
public static partial class NotificationQueries
{
    [Operation<ListNotificationsQuery>]
    [UseOffsetPaging(IncludeTotalCount = true)]
    [GraphQLDeprecated(
        "Use notificationsConnection. "
        + "An offset page shows a row twice, or skips one, when rows are added before it. Removed in 2.0.")]
    public static async Task<CollectionSegment<NotificationModel>> GetNotificationsAsync(
        IMediator mediator,
        CancellationToken cancellationToken,
        int? skip = null,
        int? take = null,
        bool? unread = null,
        string? topic = null,
        bool? open = null)
    {
        var (page, pageSize) = OffsetPaging.ToPage(skip, take);

        var result = await mediator.SendAsync<ListNotificationsQuery, PagedResult<NotificationModel>>(
            new ListNotificationsQuery(unread, topic, page, pageSize, open),
            cancellationToken);

        return result.ToSegment();
    }

    /// <summary>The same rows as <c>notifications</c>, a keyset page at a time (ADR009).</summary>
    [Operation<ListNotificationsPageQuery>]
    [UseConnection(IncludeTotalCount = true)]
    public static async Task<PageConnection<NotificationModel>> GetNotificationsConnectionAsync(
        PagingArguments paging,
        IMediator mediator,
        CancellationToken cancellationToken,
        bool? unread = null,
        string? topic = null,
        bool? open = null)
    {
        var page = await mediator.SendAsync<ListNotificationsPageQuery, Page<NotificationModel>>(
            new ListNotificationsPageQuery(new ListNotificationsQuery(unread, topic, Open: open), paging),
            cancellationToken);

        return new PageConnection<NotificationModel>(page);
    }

    [Operation<GetNotificationByIdQuery>]
    public static async Task<NotificationModel?> GetNotificationAsync(Guid id, IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetNotificationByIdQuery, NotificationModel?>(new GetNotificationByIdQuery(id), cancellationToken);

    [PortalOnly]
    [Operation<GetInboxSummaryQuery>]
    public static async Task<InboxSummaryModel> GetInboxSummaryAsync(IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetInboxSummaryQuery, InboxSummaryModel>(new GetInboxSummaryQuery(), cancellationToken);

    [Operation<GetMyNotificationSettingsQuery>]
    public static async Task<NotificationSettingsModel> GetMyNotificationSettingsAsync(IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetMyNotificationSettingsQuery, NotificationSettingsModel>(
            new GetMyNotificationSettingsQuery(), cancellationToken);

    /// <summary>One notification owed to one destination, as the sender reads it.</summary>
    [Operation<GetNotificationDeliveryQuery>]
    public static async Task<NotificationDeliveryModel?> GetNotificationDeliveryAsync(
        Guid id,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetNotificationDeliveryQuery, NotificationDeliveryModel?>(
            new GetNotificationDeliveryQuery(id), cancellationToken);

    [PortalOnly]
    [Operation<GetUnreadNotificationCountQuery>]
    public static async Task<int> GetUnreadNotificationCountAsync(IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetUnreadNotificationCountQuery, int>(new GetUnreadNotificationCountQuery(), cancellationToken);
}
