using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.Repositories.Governance;

internal sealed class AuditLogRepository(OrchestratorDbContext context) : IAuditLogRepository
{
    public IUnitOfWork UnitOfWork => context;

    public AuditLog Add(AuditLog entry) => context.AuditLog.Add(entry).Entity;

    public async Task<IReadOnlyList<AuditLog>> GetByEntityIdAsync(Guid entityId, CancellationToken ct = default) =>
        await context.AuditLog
            .AsNoTracking()
            .Where(entry => entry.EntityId == entityId)
            .OrderByDescending(entry => entry.Timestamp)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<AuditLog>> GetByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default) =>
        await context.AuditLog
            .Where(entry => ids.Contains(entry.Id))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<AuditLog>> GetLatestAsync(
        Guid entityId,
        string eventName,
        int take,
        CancellationToken ct = default) =>
        await context.AuditLog
            .AsNoTracking()
            .Where(entry => entry.EntityId == entityId && entry.EventName == eventName)
            .OrderByDescending(entry => entry.Timestamp)
            .ThenByDescending(entry => entry.Id)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, int>> CountNewerOfTheirEntitiesAsync(
        IReadOnlyCollection<AuditLog> entries,
        int upTo,
        CancellationToken ct = default)
    {
        if (upTo <= 0 || entries.Count == 0)
            return new Dictionary<Guid, int>();

        var ids = entries.Select(entry => entry.Id).ToList();

        // Each count stops at upTo on the (EntityId, Timestamp) index, so a chatty entity costs what a quiet one does.
        // Ordered though a count is the same in any order: it is the index's own, and EF warns of a limit with none.
        return await context.AuditLog.AsNoTracking()
            .Where(entry => ids.Contains(entry.Id))
            .Select(entry => new
            {
                entry.Id,
                Newer = context.AuditLog
                    .Where(newer => newer.EntityId == entry.EntityId && newer.Timestamp > entry.Timestamp)
                    .OrderBy(newer => newer.Timestamp)
                    .Take(upTo)
                    .Count()
            })
            .ToDictionaryAsync(entry => entry.Id, entry => entry.Newer, ct);
    }

    // Removed as tracked rows rather than by ExecuteDelete, so the deletion commits in the same transaction as the
    // entry recording it — a batch cannot go without the trail saying so (ADR003).
    public void Remove(IEnumerable<AuditLog> entries) => context.AuditLog.RemoveRange(entries);
}
