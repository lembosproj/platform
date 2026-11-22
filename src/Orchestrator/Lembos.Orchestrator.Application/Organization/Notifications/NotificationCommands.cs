using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

namespace Lembos.Orchestrator.Application.Organization.Notifications;

/// <remarks>
/// This command needs only the read permission. Marking entries as read is part of reading one's own inbox. The
/// handler finds only the caller's own entries, so another person's id is treated as if it did not exist.
/// </remarks>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record MarkNotificationsReadCommand(IReadOnlyList<Guid> Ids) : ICommand<MarkNotificationsReadCommand, int>;

internal sealed class MarkNotificationsReadCommandHandler(
    INotificationRepository repository,
    ICurrentPrincipal principal,
    TimeProvider clock) : IRequestHandler<MarkNotificationsReadCommand, ValueTask<int>>
{
    public async ValueTask<int> Handle(MarkNotificationsReadCommand request, CancellationToken cancellationToken)
    {
        var entries = await repository.GetForRecipientAsync(principal.RequirePrincipalId(), request.Ids, cancellationToken);
        var now = clock.GetUtcNow();

        foreach (var entry in entries)
            entry.MarkRead(now);

        return entries.Count;
    }
}

/// <inheritdoc cref="MarkNotificationsReadCommand"/>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record MarkNotificationUnreadCommand(Guid Id) : ICommand<MarkNotificationUnreadCommand>;

internal sealed class MarkNotificationUnreadCommandHandler(INotificationRepository repository, ICurrentPrincipal principal)
    : IRequestHandler<MarkNotificationUnreadCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(MarkNotificationUnreadCommand request, CancellationToken cancellationToken)
    {
        var entry = (await repository.GetForRecipientAsync(principal.RequirePrincipalId(), [request.Id], cancellationToken))
                    .SingleOrDefault()
                    ?? throw new NotFoundException("Notification", request.Id);

        entry.MarkUnread();
        return entry.Id;
    }
}

/// <inheritdoc cref="MarkNotificationsReadCommand"/>
[RequiresPermission(PermissionNames.OrganizationNotificationsRead)]
public sealed record MarkAllNotificationsReadCommand : ICommand<MarkAllNotificationsReadCommand, int>;

internal sealed class MarkAllNotificationsReadCommandHandler(
    INotificationRepository repository,
    ICurrentPrincipal principal,
    TimeProvider clock) : IRequestHandler<MarkAllNotificationsReadCommand, ValueTask<int>>
{
    public async ValueTask<int> Handle(MarkAllNotificationsReadCommand request, CancellationToken cancellationToken)
    {
        var entries = await repository.GetUnreadAsync(principal.RequirePrincipalId(), cancellationToken);
        var now = clock.GetUtcNow();

        foreach (var entry in entries)
            entry.MarkRead(now);

        return entries.Count;
    }
}
