using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

public interface INotificationDestinationRepository : IRepository<NotificationDestination>
{
    Task<NotificationDestination?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Every destination of these owners — a person's own, or the groups along an owner's chain.</summary>
    Task<IReadOnlyList<NotificationDestination>> GetForOwnersAsync(
        DestinationOwner ownerType,
        IReadOnlyCollection<Guid> ownerIds,
        CancellationToken ct = default);

    void Add(NotificationDestination destination);

    void Remove(NotificationDestination destination);
}

public interface INotificationDeliveryRepository : IRepository<NotificationDelivery>
{
    Task<NotificationDelivery?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// The destinations already owed what one audit entry tells, so a delivery that runs again owes nothing twice.
    /// </summary>
    Task<IReadOnlyCollection<Guid>> GetDestinationsOwedAsync(Guid auditEntryId, CancellationToken ct = default);

    /// <summary>What was owed about <paramref name="scope"/>.</summary>
    Task<IReadOnlyList<NotificationDelivery>> GetForScopeAsync(string scope, CancellationToken ct = default);

    void Add(NotificationDelivery delivery);
}
