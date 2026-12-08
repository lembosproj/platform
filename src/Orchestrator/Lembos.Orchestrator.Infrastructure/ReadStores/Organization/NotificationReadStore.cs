using System.Linq.Expressions;
using GreenDonut.Data;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Organization;

internal sealed class NotificationReadStore(OrchestratorDbContext context) : INotificationReadStore
{
    public async Task<PagedResult<NotificationModel>> ListAsync(
        Guid recipientId,
        bool? unread,
        NotificationTopic? topic,
        int page,
        int pageSize,
        bool? open = null,
        CancellationToken ct = default)
    {
        var (normalizedPage, normalizedSize, skip) = ReadStoreMapping.Normalize(page, pageSize);
        var source = Listed(recipientId, unread, topic, open);

        var total = await source.CountAsync(ct);
        var rows = await source.Skip(skip).Take(normalizedSize).ToListAsync(ct);

        return new PagedResult<NotificationModel>([.. rows.Select(Map)], normalizedPage, normalizedSize, total);
    }

    public async Task<Page<NotificationModel>> ListPageAsync(
        Guid recipientId,
        bool? unread,
        NotificationTopic? topic,
        bool? open,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        var page = await Listed(recipientId, unread, topic, open).ReadPageAsync(paging, ct);
        return page.MapItems(paging, Map);
    }

    /// <summary>One person's inbox as both reads page it: newest first, ending on the id.</summary>
    private IQueryable<Notification> Listed(Guid recipientId, bool? unread, NotificationTopic? topic, bool? open)
    {
        var source = context.Notifications.AsNoTracking().Where(notification => notification.RecipientId == recipientId);

        if (unread is { } wanted)
            source = wanted ? source.Where(notification => notification.ReadAt == null) : source.Where(notification => notification.ReadAt != null);
        if (topic is { } only)
            source = source.Where(notification => notification.Topic == only);
        if (open is { } wantsOpen)
            source = wantsOpen
                ? source.Where(IsOpen)
                : source.Where(notification => notification.ReadAt != null
                                               && (!Approvals.Contains(notification.Topic) || notification.SettledAt != null));

        return source
            .OrderByDescending(notification => notification.RaisedAt)
            .ThenByDescending(notification => notification.Id);
    }

    public async Task<NotificationModel?> GetAsync(Guid recipientId, Guid id, CancellationToken ct = default) =>
        await context.Notifications.AsNoTracking()
            .Where(notification => notification.RecipientId == recipientId && notification.Id == id)
            .FirstOrDefaultAsync(ct) is { } found
            ? Map(found)
            : null;

    public async Task<InboxSummaryModel> SummarizeAsync(Guid recipientId, CancellationToken ct = default)
    {
        var mine = context.Notifications.AsNoTracking().Where(notification => notification.RecipientId == recipientId);

        return new InboxSummaryModel(
            await mine.CountAsync(notification => notification.ReadAt == null, ct),
            await mine.CountAsync(notification => Approvals.Contains(notification.Topic) && notification.SettledAt == null, ct));
    }

    /// <summary>The topics that ask the reader to decide. They stay open until answered, read or not.</summary>
    private static readonly NotificationTopic[] Approvals =
        [NotificationTopic.PlanApprovalNeeded, NotificationTopic.ReleaseApprovalNeeded];

    /// <summary>Still needs its reader: unread, or a question nothing has answered.</summary>
    private static readonly Expression<Func<Notification, bool>> IsOpen = notification =>
        notification.ReadAt == null || (Approvals.Contains(notification.Topic) && notification.SettledAt == null);

    public Task<int> CountUnreadAsync(Guid recipientId, CancellationToken ct = default) =>
        context.Notifications.CountAsync(
            notification => notification.RecipientId == recipientId && notification.ReadAt == null, ct);

    private static NotificationModel Map(Notification notification) =>
        new(
            notification.Id,
            notification.Topic.ToString(),
            notification.Title,
            notification.Summary,
            new NotificationPageDto(
                notification.Opens.Type,
                notification.Opens.Id,
                notification.Opens.Name,
                notification.Opens.Slot,
                notification.Opens.GroupExecutionId,
                notification.Opens.ReleaseId,
                notification.Opens.Version,
                notification.Opens.WorkflowId),
            notification.RaisedAt,
            notification.ReadAt,
            notification.SettledAt,
            notification.Settlement);
}
