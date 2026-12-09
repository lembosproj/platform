using DispatchR.Abstractions.Send;
using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

namespace Lembos.Orchestrator.Application.Organization.Notifications;

// ── Read models ──

/// <summary>An entry in the caller's inbox (ADR019).</summary>
/// <param name="Topic">
/// A <c>NotificationTopic</c>: <c>PlanApprovalNeeded</c>, <c>ReleaseApprovalNeeded</c>, <c>InstanceWorkFailed</c>,
/// <c>ReleaseFailed</c>, <c>CheckFailed</c>, <c>ReleaseAwaitsDependency</c>, <c>DrainOverdue</c> or
/// <c>InstanceDrifted</c>.
/// </param>
/// <param name="Summary">What happened, in the audit trail's words.</param>
/// <param name="Opens">The page its decision or its fix is made on.</param>
/// <param name="Settlement">
/// How it ended, for example <c>Approved</c> or <c>Recovered</c>, once something elsewhere answered it.
/// </param>
public sealed record NotificationModel(
    Guid Id,
    string Topic,
    string Title,
    string Summary,
    NotificationPageDto Opens,
    DateTimeOffset RaisedAt,
    DateTimeOffset? ReadAt,
    DateTimeOffset? SettledAt,
    string? Settlement);

/// <summary>Where a notification opens, as ids. The Portal turns them into its own address.</summary>
/// <param name="Type">
/// The entity type of the page: <c>component</c>, <c>resource</c>, <c>environment</c>, <c>execution-target</c>,
/// <c>credential</c> or <c>blueprint</c>.
/// </param>
/// <param name="Name">The text of the link: the entity's name when the notification was raised.</param>
/// <param name="Slot">The slot that the work is about, when there is one.</param>
/// <param name="GroupExecutionId">The group execution to open beside it.</param>
/// <param name="ReleaseId">The release to open it on.</param>
/// <param name="Version">The version to open, on a versioned page.</param>
/// <param name="WorkflowId">The workflow to open beside it.</param>
public sealed record NotificationPageDto(
    string Type,
    Guid Id,
    string? Name,
    string? Slot,
    Guid? GroupExecutionId,
    Guid? ReleaseId,
    string? Version,
    Guid? WorkflowId = null);

/// <summary>
/// The counts of what the inbox holds for its owner: what they have not read, and what still waits for them.
/// </summary>
/// <param name="AwaitingDecision">Approvals asked of them that nothing has answered yet, whether read or not.</param>
public sealed record InboxSummaryModel(int Unread, int AwaitingDecision);

/// <summary>Reads one person's inbox, and never anybody else's.</summary>
public interface INotificationReadStore
{

    /// <summary>One person's inbox, newest first, a keyset page at a time (ADR009).</summary>
    Task<Page<NotificationModel>> ListAsync(
        Guid recipientId,
        bool? unread,
        NotificationTopic? topic,
        bool? open,
        PagingArguments paging,
        CancellationToken ct = default);

    Task<NotificationModel?> GetAsync(Guid recipientId, Guid id, CancellationToken ct = default);

    Task<int> CountUnreadAsync(Guid recipientId, CancellationToken ct = default);

    Task<InboxSummaryModel> SummarizeAsync(Guid recipientId, CancellationToken ct = default);
}

/// <summary>The caller's inbox, newest first.</summary>
/// <param name="Unread">True for what they have not read, and false for what they have read. Null returns both.</param>
/// <param name="Topic">A <c>NotificationTopic</c>, to narrow to one.</param>
/// <param name="Open">
/// True for what still needs them: unread entries, and approvals that nothing has answered. Reading an approval does
/// not answer it. False for the rest. The home page shows these first.
/// </param>
public sealed record ListNotificationsFilter(
    bool? Unread = null,
    [property: AcceptedValues(typeof(NotificationTopic))] string? Topic = null,
    bool? Open = null);

/// <summary>The caller's inbox as <see cref="ListNotificationsFilter"/> reads it, a keyset page at a time.</summary>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record ListNotificationsQuery(ListNotificationsFilter Filter, PagingArguments Paging)
    : IQuery<ListNotificationsQuery, Page<NotificationModel>>;

internal sealed class ListNotificationsQueryHandler(INotificationReadStore store, ICurrentPrincipal principal)
    : IRequestHandler<ListNotificationsQuery, ValueTask<Page<NotificationModel>>>
{
    public async ValueTask<Page<NotificationModel>> Handle(
        ListNotificationsQuery request,
        CancellationToken cancellationToken) =>
        await store.ListAsync(
            principal.RequirePrincipalId(),
            request.Filter.Unread,
            request.Filter.Topic is { Length: > 0 } topic
                ? RequestMapping.ToEnum<NotificationTopic>(topic, "topic")
                : null,
            request.Filter.Open,
            request.Paging,
            cancellationToken);
}

/// <summary>One of the caller's notifications, or null. A notification of somebody else's also returns null.</summary>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record GetNotificationByIdQuery(Guid Id) : IQuery<GetNotificationByIdQuery, NotificationModel?>;

internal sealed class GetNotificationByIdQueryHandler(INotificationReadStore store, ICurrentPrincipal principal)
    : IRequestHandler<GetNotificationByIdQuery, ValueTask<NotificationModel?>>
{
    public async ValueTask<NotificationModel?> Handle(GetNotificationByIdQuery request, CancellationToken cancellationToken) =>
        await store.GetAsync(principal.RequirePrincipalId(), request.Id, cancellationToken);
}

/// <summary>The counts of the caller's inbox, which are the first two figures on the home page.</summary>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record GetInboxSummaryQuery : IQuery<GetInboxSummaryQuery, InboxSummaryModel>;

internal sealed class GetInboxSummaryQueryHandler(INotificationReadStore store, ICurrentPrincipal principal)
    : IRequestHandler<GetInboxSummaryQuery, ValueTask<InboxSummaryModel>>
{
    public async ValueTask<InboxSummaryModel> Handle(GetInboxSummaryQuery request, CancellationToken cancellationToken) =>
        await store.SummarizeAsync(principal.RequirePrincipalId(), cancellationToken);
}

/// <summary>How many entries in the caller's inbox they have not read — the number on the bell.</summary>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record GetUnreadNotificationCountQuery : IQuery<GetUnreadNotificationCountQuery, int>;

internal sealed class GetUnreadNotificationCountQueryHandler(INotificationReadStore store, ICurrentPrincipal principal)
    : IRequestHandler<GetUnreadNotificationCountQuery, ValueTask<int>>
{
    public async ValueTask<int> Handle(GetUnreadNotificationCountQuery request, CancellationToken cancellationToken) =>
        await store.CountUnreadAsync(principal.RequirePrincipalId(), cancellationToken);
}
