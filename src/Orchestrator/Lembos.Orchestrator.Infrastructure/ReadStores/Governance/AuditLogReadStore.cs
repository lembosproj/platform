using GreenDonut.Data;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Users;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Infrastructure.ReadStores.Governance;

internal sealed class AuditLogReadStore(OrchestratorDbContext context) : IAuditLogReadStore
{
    public async Task<IReadOnlyList<AuditLogEntryModel>> GetForEntityAsync(
        Guid entityId,
        CancellationToken ct = default) =>
        await context.AuditLog.AsNoTracking()
            .Include(entry => entry.Actor)
            .Where(entry => entry.EntityId == entityId)
            .OrderByDescending(entry => entry.Timestamp)
            .Select(entry => Project(entry))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<string>> ListPayloadsAsync(
        IReadOnlyCollection<Guid> entityIds,
        string eventName,
        CancellationToken ct = default) =>
        await context.AuditLog.AsNoTracking()
            .Where(entry => entityIds.Contains(entry.EntityId) && entry.EventName == eventName && entry.Payload != null)
            .Select(entry => entry.Payload!)
            .ToListAsync(ct);

    public async Task<PagedResult<AuditLogEntryModel>> ListAsync(
        ListAuditLogQuery query,
        CancellationToken ct = default)
    {
        var (page, pageSize, skip) = ReadStoreMapping.Normalize(query.Page, query.PageSize);
        var source = Listed(query);

        var total = await source.CountAsync(ct);
        var items = await source
            .Skip(skip).Take(pageSize)
            .Select(entry => Project(entry))
            .ToListAsync(ct);

        return new PagedResult<AuditLogEntryModel>(items, page, pageSize, total);
    }

    public async Task<Page<AuditLogEntryModel>> ListPageAsync(
        ListAuditLogQuery filter,
        PagingArguments paging,
        CancellationToken ct = default)
    {
        // Projected after the read rather than in it: the keyset is read from the query's order, which a projection
        // in SQL would hide.
        var page = await Listed(filter).ReadPageAsync(paging, ct);
        return page.MapItems(paging, Project);
    }

    /// <summary>The entries <paramref name="query"/> asks for: newest first, ending on the id.</summary>
    private IQueryable<AuditLog> Listed(ListAuditLogQuery query) =>
        Filtered(query)
            .Include(entry => entry.Actor)
            .OrderByDescending(entry => entry.Timestamp)
            .ThenByDescending(entry => entry.Id);

    public async Task<IReadOnlyList<AuditEventCountDto>> CountByEventAsync(
        ListAuditLogQuery query,
        CancellationToken ct = default)
    {
        var counts = await Filtered(query with { EventNames = null })
            .GroupBy(entry => entry.EventName)
            .Select(group => new { EventName = group.Key, Count = group.Count() })
            .ToListAsync(ct);

        return [.. counts.OrderBy(count => count.EventName, StringComparer.Ordinal)
            .Select(count => new AuditEventCountDto(count.EventName, count.Count))];
    }

    /// <summary>The entries a query's filters leave, unordered and unpaged: what the list pages and the counts group.</summary>
    private IQueryable<AuditLog> Filtered(ListAuditLogQuery query)
    {
        var source = context.AuditLog.AsNoTracking();

        if (query.EntityId is { } entityId)
            source = source.Where(entry => entry.EntityId == entityId);

        // The subject and everything delivered for it, as one trail. Each child is found by the reference it
        // carries to its subject — a converted column the query compares whole — and the ids are left as
        // subqueries so the database does the union; nothing is loaded to be filtered here.
        if (query.SubjectId is { } subjectId && !string.IsNullOrWhiteSpace(query.SubjectType))
        {
            var subject = EntityRef.To(query.SubjectType.Trim().ToLowerInvariant(), subjectId);

            var specs = context.InstanceSpecs.Where(spec => spec.SubjectRef == subject).Select(spec => spec.Id);
            // Its releases are workflows, as are its applies and teardowns: each writes its own entries on the workflow.
            var workflows = context.Workflows.Where(workflow => workflow.Subject == subject).Select(workflow => workflow.Id);
            var instances = context.WorkloadInstances
                .Where(instance => instance.SubjectRef == subject)
                .Select(instance => instance.Id);

            source = source.Where(entry =>
                entry.EntityId == subjectId
                || specs.Contains(entry.EntityId)
                || workflows.Contains(entry.EntityId)
                || instances.Contains(entry.EntityId));
        }
        if (!string.IsNullOrWhiteSpace(query.EntityType))
            source = source.Where(entry => entry.EntityType == query.EntityType);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            source = source.Where(entry =>
                (entry.Description != null && entry.Description.Contains(term))
                || (entry.EntityName != null && entry.EntityName.Contains(term)));
        }
        if (query.EventNames is { Count: > 0 } eventNames)
            source = source.Where(entry => eventNames.Contains(entry.EventName));
        if (query.ActorId is { } actorId)
            source = source.Where(entry => entry.ActorId == actorId);

        // Filtered on the stored discriminator through OfType, so the database narrows the set rather than
        // the application filtering a page it has already paid to fetch and count.
        if (query.ActorType is { } actorType)
        {
            source = actorType is ActorType.ServiceAccount
                ? source.Where(entry => entry.Actor is ServiceAccount)
                : source.Where(entry => entry.Actor is User);
        }
        // Bounds arrive in whatever offset the caller's clock had, and Npgsql refuses to write a non-zero offset
        // to a timestamptz parameter — so a range picked on a calendar in Berlin failed the whole query.
        if (query.From is { } from)
        {
            var fromUtc = from.ToUniversalTime();
            source = source.Where(entry => entry.Timestamp >= fromUtc);
        }
        if (query.To is { } to)
        {
            var toUtc = to.ToUniversalTime();
            source = source.Where(entry => entry.Timestamp <= toUtc);
        }

        return source;
    }

    public async Task<IReadOnlyList<Guid>> ListRecordedBeforeAsync(
        DateTimeOffset cutoff,
        int keepPerEntity,
        int take,
        CancellationToken ct = default)
    {
        var cutoffUtc = cutoff.ToUniversalTime();
        var source = context.AuditLog.AsNoTracking().Where(entry => entry.Timestamp < cutoffUtc);

        // The floor in SQL as AuditLog.IsKeptByFloor states it: past the age, an entry goes when its type is exempt, or
        // when its entity has at least keepPerEntity newer ones. Asked as "is there a keepPerEntity-th newer entry", so
        // the index walk stops there rather than counting every entry a chatty entity has. Ordered though the answer is
        // the same in any order: it is the (EntityId, Timestamp) index's own, so it costs nothing, and an offset with no
        // order is one EF warns of on every first run.
        if (keepPerEntity > 0)
        {
            var exempt = AuditLog.FloorExempt;

            source = source.Where(entry =>
                exempt.Contains(entry.EntityType)
                || context.AuditLog
                    .Where(newer => newer.EntityId == entry.EntityId && newer.Timestamp > entry.Timestamp)
                    .OrderBy(newer => newer.Timestamp)
                    .Skip(keepPerEntity - 1)
                    .Any());
        }

        // On the timestamp index, oldest first, so each page is the next stretch of the trail's beginning.
        return await source
            .OrderBy(entry => entry.Timestamp)
            .Take(take)
            .Select(entry => entry.Id)
            .ToListAsync(ct);
    }

    public async Task<DateTimeOffset?> OldestRecordedAtAsync(CancellationToken ct = default) =>
        await context.AuditLog.AsNoTracking()
            .OrderBy(entry => entry.Timestamp)
            .Select(entry => (DateTimeOffset?)entry.Timestamp)
            .FirstOrDefaultAsync(ct);

    private static AuditLogEntryModel Project(AuditLog entry) => new(
        entry.Id,
        entry.EntityId,
        entry.EntityType,
        entry.EntityName,
        entry.EventName,
        entry.Description,
        entry.Timestamp,
        // Through the shared mapper so the audit log reports the actor's type the same way every other read
        // does — an audit trail that could not say "an integration did this" would be the one place it matters most.
        ReadStoreMapping.ToActor(entry.Actor),
        entry.CorrelationId,
        entry.Payload,
        entry.PayloadType);
}
