using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Governance.AuditLogs;

/// <summary>
/// How long an audit entry is kept before retention removes it, and how many entries of each entity are kept whatever
/// their age (ADR003).
/// </summary>
/// <param name="KeptFor">The age, measured from when the entry was recorded. Zero keeps every entry.</param>
/// <param name="KeepPerEntity">
/// How many of each entity's newest entries are kept past the age, except for workflows, group executions and
/// artifacts (<see cref="AuditLog.IsKeptByFloor"/>). Zero keeps none.
/// </param>
public sealed record AuditRetention(TimeSpan KeptFor, int KeepPerEntity = 0) : RetentionAge(KeptFor)
{
    /// <summary>Keeps everything. A host that does not configure retention gets this.</summary>
    public static readonly AuditRetention KeepForever = new(TimeSpan.Zero);

    /// <summary>
    /// The most entries that one batch removes. So it is also the most entries that the one entry each batch leaves
    /// can count.
    /// </summary>
    /// <remarks>
    /// Deleting a few hundred rows by key is one statement that holds row locks for milliseconds. So a year's backlog
    /// is removed in many short transactions, not in one that holds the table while a page waits for it.
    /// </remarks>
    public const int MaxBatch = 200;
}

// ── Reading ──

/// <summary>
/// What the trail keeps, as a page shows it: the age, the floor, how far back it reaches, and the notice sentence.
/// </summary>
/// <param name="KeptFor">Null where every entry is kept.</param>
/// <param name="KeepPerEntity">
/// How many of each entity's newest entries are kept past the age, except for workflows, group executions and
/// artifacts. Null where every entry is kept, or where none is kept past the age.
/// </param>
/// <param name="Cutoff">
/// Entries recorded before this are due for removal, unless the floor keeps them. Null where every entry is kept.
/// </param>
/// <param name="Since">
/// The earliest moment for which a reader can still find entries. It is the cutoff, or the oldest entry when the floor,
/// or a sweep that has not run yet, keeps some entries from before the cutoff. Null where every entry is kept. A date
/// picker stops at this moment.
/// </param>
/// <param name="Notice">
/// For example <c>Entries older than 365 days are removed</c>. Null where every entry is kept. The server words it,
/// not each page, so the audit page and every Audit tab show the same sentence.
/// </param>
public sealed record AuditRetentionModel(
    TimeSpan? KeptFor,
    int? KeepPerEntity,
    DateTimeOffset? Cutoff,
    DateTimeOffset? Since,
    string? Notice);

/// <summary>The retention in force, so that pages show it without having to know it.</summary>
[RequiresPermission(PermissionNames.GovernanceAuditLogRead)]
public sealed record GetAuditRetentionQuery : IQuery<GetAuditRetentionQuery, AuditRetentionModel>;

internal sealed class GetAuditRetentionQueryHandler(IAuditLogReadStore store, AuditRetention retention, TimeProvider clock)
    : IRequestHandler<GetAuditRetentionQuery, ValueTask<AuditRetentionModel>>
{
    public async ValueTask<AuditRetentionModel> Handle(GetAuditRetentionQuery request, CancellationToken cancellationToken)
    {
        if (retention.CutoffAt(clock.GetUtcNow()) is not { } cutoff)
            return new AuditRetentionModel(null, null, null, null, null);

        var oldest = await store.OldestRecordedAtAsync(cancellationToken);
        var floor = retention.KeepPerEntity > 0 ? retention.KeepPerEntity : (int?)null;
        var age = Retention.Age(retention.KeptFor);

        return new AuditRetentionModel(
            retention.KeptFor,
            floor,
            cutoff,
            oldest is { } first && first < cutoff ? first : cutoff,
            floor is { } kept
                ? $"Entries older than {age} are removed, though everything but workflows, group executions and artifacts keeps "
                  + $"its newest {EventWording.Number(kept)}"
                : $"Entries older than {age} are removed");
    }
}

// ── Retention ──

/// <summary>
/// The entries past the retention age, oldest first — what the Worker's sweep removes next.
/// </summary>
/// <remarks>
/// The age is the Orchestrator's own setting, not the caller's, so a caller cannot shorten it. Empty where retention
/// is off. The query needs the sweep's own permission, not the read permission. The ids alone say nothing, and the
/// account that sweeps should not read the trail.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Retention.AuditLog)]
public sealed record ListAuditEntriesPastRetentionQuery(int Take = AuditRetention.MaxBatch)
    : IQuery<ListAuditEntriesPastRetentionQuery, IReadOnlyList<Guid>>;

internal sealed class ListAuditEntriesPastRetentionQueryHandler(
    IAuditLogReadStore store,
    AuditRetention retention,
    TimeProvider clock)
    : IRequestHandler<ListAuditEntriesPastRetentionQuery, ValueTask<IReadOnlyList<Guid>>>
{
    public async ValueTask<IReadOnlyList<Guid>> Handle(
        ListAuditEntriesPastRetentionQuery request,
        CancellationToken cancellationToken)
    {
        if (retention.CutoffAt(clock.GetUtcNow()) is not { } cutoff)
            return [];

        // Narrowed in SQL by when the entry was recorded and what the floor keeps; whether the batch may go is the
        // domain's answer, asked again by the command that removes it.
        return await store.ListRecordedBeforeAsync(cutoff, retention.KeepPerEntity, request.Take, cancellationToken);
    }
}

/// <summary>
/// Removes a batch of audit entries under the retention policy, leaving one entry that says how many went and the
/// cutoff they went under (ADR003).
/// </summary>
/// <remarks>
/// Idempotent by state. Entries that are already gone are not found, and a batch that finds none removes nothing and
/// records nothing. That is what a sweep meets when it retries after its commit. The whole batch is refused when any
/// entry found is not due, or is among the newest entries that its entity keeps whatever their age.
/// Returns how many entries were removed.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Retention.AuditLog)]
public sealed record RemoveAuditEntriesPastRetentionCommand(IReadOnlyList<Guid> EntryIds)
    : ICommand<RemoveAuditEntriesPastRetentionCommand, int>;

internal sealed class RemoveAuditEntriesPastRetentionCommandHandler(
    IAuditLogRepository repository,
    AuditRetention retention,
    ICurrentPrincipal principal,
    TimeProvider clock)
    : IRequestHandler<RemoveAuditEntriesPastRetentionCommand, ValueTask<int>>
{
    public async ValueTask<int> Handle(RemoveAuditEntriesPastRetentionCommand request, CancellationToken cancellationToken)
    {
        var batch = await repository.GetByIdsAsync(request.EntryIds, cancellationToken);

        if (batch.Count == 0)
            return 0;

        var removed = AuditLog.RemovePastRetention(
            batch,
            await repository.CountNewerOfTheirEntitiesAsync(batch, retention.KeepPerEntity, cancellationToken),
            retention.KeptFor,
            clock.GetUtcNow(),
            retention.KeepPerEntity,
            principal.PrincipalId);

        // After the domain agreed, so a refusal removes nothing.
        repository.Remove(batch);
        return removed;
    }
}
