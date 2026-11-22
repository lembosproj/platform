using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Organization;

internal sealed class NotificationRepository(OrchestratorDbContext context) : INotificationRepository
{
    public IUnitOfWork UnitOfWork => context;

    public async Task<IReadOnlyList<Notification>> GetByScopeAsync(string scope, CancellationToken ct = default) =>
        await context.Notifications.Where(notification => notification.Scope == scope).ToListAsync(ct);

    public async Task<IReadOnlyList<Notification>> GetForRecipientAsync(
        Guid recipientId,
        IReadOnlyCollection<Guid> ids,
        CancellationToken ct = default) =>
        await context.Notifications
            .Where(notification => notification.RecipientId == recipientId && ids.Contains(notification.Id))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Notification>> GetUnreadAsync(Guid recipientId, CancellationToken ct = default) =>
        await context.Notifications
            .Where(notification => notification.RecipientId == recipientId && notification.ReadAt == null)
            .ToListAsync(ct);

    public void Add(Notification notification) => context.Notifications.Add(notification);
}
