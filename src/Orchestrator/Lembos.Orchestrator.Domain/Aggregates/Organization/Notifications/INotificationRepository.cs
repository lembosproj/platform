using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

public interface INotificationRepository : IRepository<Notification>
{
    /// <summary>Every recipient's entry for a scope.</summary>
    Task<IReadOnlyList<Notification>> GetByScopeAsync(string scope, CancellationToken ct = default);

    /// <summary>One person's entries among <paramref name="ids"/>; anybody else's are not found.</summary>
    Task<IReadOnlyList<Notification>> GetForRecipientAsync(Guid recipientId, IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

    Task<IReadOnlyList<Notification>> GetUnreadAsync(Guid recipientId, CancellationToken ct = default);

    void Add(Notification notification);
}
