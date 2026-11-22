using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;

public interface IAuditLogRepository
{
    IUnitOfWork UnitOfWork { get; }
    AuditLog Add(AuditLog entry);
    Task<IReadOnlyList<AuditLog>> GetByEntityIdAsync(Guid entityId, CancellationToken ct = default);

    /// <summary>The entries of <paramref name="ids"/> that still exist, tracked, for retention to remove.</summary>
    Task<IReadOnlyList<AuditLog>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

    /// <summary>The newest <paramref name="take"/> entries one event of one entity wrote, newest first.</summary>
    Task<IReadOnlyList<AuditLog>> GetLatestAsync(Guid entityId, string eventName, int take, CancellationToken ct = default);

    /// <summary>
    /// For each entry, how many entries of the same entity were recorded after it, counted no further than
    /// <paramref name="upTo"/>. <see cref="AuditLog.IsKeptByFloor"/> asks for this.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, int>> CountNewerOfTheirEntitiesAsync(
        IReadOnlyCollection<AuditLog> entries,
        int upTo,
        CancellationToken ct = default);

    void Remove(IEnumerable<AuditLog> entries);
}
