using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Organization;

internal sealed class NotificationDestinationRepository(OrchestratorDbContext context) : INotificationDestinationRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Task<NotificationDestination?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.NotificationDestinations.FirstOrDefaultAsync(destination => destination.Id == id, ct);

    public async Task<IReadOnlyList<NotificationDestination>> GetForOwnersAsync(
        DestinationOwner ownerType,
        IReadOnlyCollection<Guid> ownerIds,
        CancellationToken ct = default) =>
        await context.NotificationDestinations
            .Where(destination => destination.OwnerType == ownerType && ownerIds.Contains(destination.OwnerId))
            .ToListAsync(ct);

    public void Add(NotificationDestination destination) => context.NotificationDestinations.Add(destination);

    public void Remove(NotificationDestination destination) => context.NotificationDestinations.Remove(destination);
}

internal sealed class NotificationDeliveryRepository(OrchestratorDbContext context) : INotificationDeliveryRepository
{
    public IUnitOfWork UnitOfWork => context;

    public Task<NotificationDelivery?> GetAsync(Guid id, CancellationToken ct = default) =>
        context.NotificationDeliveries.FirstOrDefaultAsync(delivery => delivery.Id == id, ct);

    public async Task<IReadOnlyCollection<Guid>> GetDestinationsOwedAsync(Guid auditEntryId, CancellationToken ct = default) =>
        await context.NotificationDeliveries
            .Where(delivery => delivery.AuditEntryId == auditEntryId)
            .Select(delivery => delivery.DestinationId)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<NotificationDelivery>> GetForScopeAsync(string scope, CancellationToken ct = default) =>
        await context.NotificationDeliveries.Where(delivery => delivery.Scope == scope).ToListAsync(ct);

    public void Add(NotificationDelivery delivery) => context.NotificationDeliveries.Add(delivery);
}
