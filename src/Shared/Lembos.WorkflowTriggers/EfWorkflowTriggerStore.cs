using Microsoft.EntityFrameworkCore;

namespace Lembos.WorkflowTriggers;

/// <summary>
/// The trigger table over Entity Framework, serving both services.
/// </summary>
/// <remarks>
/// The claim is raw SQL rather than LINQ, because LINQ cannot express what it needs: the lease written and the
/// leased rows returned in <em>one</em> statement. With a read and then an update, two replicas could read the
/// same row before either wrote. Temporal would reject the duplicate start, but only after both had done the
/// work of preparing it, and only for as long as the workflow id stayed derived from the row.
/// </remarks>
internal sealed class EfWorkflowTriggerStore<TContext>(TContext context, TimeProvider clock)
    : IWorkflowTriggerStore
    where TContext : DbContext, IWorkflowTriggerContext
{
    public async Task<IReadOnlyList<WorkflowTrigger>> ClaimAsync(
        int batchSize,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();

        var claimed = await context.WorkflowTriggers
            .FromSqlRaw(ClaimSql(context), now, now + leaseDuration, batchSize)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        return claimed;
    }

    public async Task CompleteAsync(Guid triggerId, CancellationToken cancellationToken) =>
        await context.WorkflowTriggers
            .Where(trigger => trigger.Id == triggerId)
            .ExecuteDeleteAsync(cancellationToken);

    public async Task DeferAsync(
        Guid triggerId,
        TimeSpan retryAfter,
        string error,
        CancellationToken cancellationToken)
    {
        var retryAt = clock.GetUtcNow() + retryAfter;

        // Truncated to the column, because the interesting part of an exception message is its start and a
        // provider that rejects an over-long value would turn "this start failed" into "and the record of
        // why it failed also failed".
        var recorded = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;

        await context.WorkflowTriggers
            .Where(trigger => trigger.Id == triggerId)
            .ExecuteUpdateAsync(
                update => update
                    .SetProperty(trigger => trigger.LeasedUntil, retryAt)
                    .SetProperty(trigger => trigger.LastError, recorded),
                cancellationToken);
    }

    public async Task<WorkflowTriggerSnapshot> SnapshotAsync(CancellationToken cancellationToken)
    {
        var oldest = await context.WorkflowTriggers
            .AsNoTracking()
            .OrderBy(trigger => trigger.Id)
            .Select(trigger => (DateTimeOffset?)trigger.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (oldest is null)
            return WorkflowTriggerSnapshot.Empty;

        var pending = await context.WorkflowTriggers.CountAsync(cancellationToken);

        return new WorkflowTriggerSnapshot(pending, clock.GetUtcNow() - oldest.Value);
    }

    private const int MaxErrorLength = 2048;

    /// <summary>
    /// Leases a batch and returns it, in one atomic statement.
    /// </summary>
    /// <remarks>
    /// The <c>NOT EXISTS</c> gives the per-partition ordering: a row is claimable only when no older row for its
    /// partition still exists. A row is kept until its workflow has actually been started. So at most one trigger
    /// per aggregate is ever in progress, and it is always the oldest.
    /// <para>
    /// It is expressed that way rather than as <c>DISTINCT ON</c> because Postgres refuses <c>FOR UPDATE</c>
    /// alongside <c>DISTINCT</c>, and the row lock is what keeps two replicas off the same row.
    /// </para>
    /// </remarks>
    private static string ClaimSql(DbContext context)
    {
        // SQLite takes a write lock over the whole database, so there is no second writer to skip and no
        // clause to write; Postgres needs both. The statement is otherwise identical, which is the point —
        // one claim with one set of ordering rules, not one per provider.
        var locking = context.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) is true
            ? string.Empty
            : "FOR UPDATE SKIP LOCKED";

        // Doubled interpolation, so the {0}/{1}/{2} that FromSqlRaw turns into bound parameters survive as
        // literal text while the table name is substituted here.
        return $$"""
            UPDATE "{{WorkflowTriggerConfiguration.TableName}}" AS t
            SET "LeasedUntil" = {1}, "Attempts" = t."Attempts" + 1
            WHERE t."Id" IN (
                SELECT c."Id"
                FROM "{{WorkflowTriggerConfiguration.TableName}}" AS c
                WHERE c."LeasedUntil" <= {0}
                  AND NOT EXISTS (
                      SELECT 1
                      FROM "{{WorkflowTriggerConfiguration.TableName}}" AS older
                      WHERE older."PartitionKey" = c."PartitionKey"
                        AND older."Id" < c."Id"
                  )
                ORDER BY c."Id"
                LIMIT {2}
                {{locking}}
            )
            RETURNING *
            """;
    }
}
