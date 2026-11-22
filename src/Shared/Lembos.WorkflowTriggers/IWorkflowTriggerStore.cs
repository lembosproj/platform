namespace Lembos.WorkflowTriggers;

/// <summary>
/// How the dispatcher reaches the trigger table.
/// </summary>
/// <remarks>
/// A port, so the dispatcher can be tested without a database, and so a service whose store this package does
/// not implement can supply its own. The default, <see cref="EfWorkflowTriggerStore{TContext}"/>, serves both
/// services.
/// </remarks>
public interface IWorkflowTriggerStore
{
    /// <summary>
    /// Leases up to <paramref name="batchSize"/> claimable triggers, at most one per partition.
    /// </summary>
    /// <remarks>
    /// The dispatcher relies on two guarantees. Claiming is <b>exclusive</b>: two replicas that poll the same
    /// table take different rows. Claiming is also <b>ordered per partition</b>: only a partition's oldest row is
    /// claimable. So triggers for one aggregate start in the order they were written, and a second one is not
    /// claimable while the first is still owed.
    /// </remarks>
    Task<IReadOnlyList<WorkflowTrigger>> ClaimAsync(
        int batchSize,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken);

    /// <summary>Deletes a trigger whose workflow Temporal now owns.</summary>
    Task CompleteAsync(Guid triggerId, CancellationToken cancellationToken);

    /// <summary>
    /// Records why a start failed and when to try again. Never deletes.
    /// </summary>
    /// <remarks>
    /// This mechanism must never drop owed work, so no failure path removes a row. A trigger that nothing can
    /// start stays in the table. That is why the dispatcher reports
    /// <see cref="WorkflowTriggerSnapshot.OldestPendingAge"/> rather than trusting someone to read a log line.
    /// </remarks>
    Task DeferAsync(Guid triggerId, TimeSpan retryAfter, string error, CancellationToken cancellationToken);

    /// <summary>What is currently owed, for the gauges.</summary>
    Task<WorkflowTriggerSnapshot> SnapshotAsync(CancellationToken cancellationToken);
}

/// <summary>What the table holds right now.</summary>
/// <param name="Pending">Rows owed, claimed or not.</param>
/// <param name="OldestPendingAge">
/// How long the oldest owed row has been waiting. Alerts are built on this number. A healthy dispatcher keeps it
/// at a few seconds. Only a stopped dispatcher, or one that always fails, lets it grow without limit.
/// </param>
public readonly record struct WorkflowTriggerSnapshot(int Pending, TimeSpan OldestPendingAge)
{
    /// <summary>Nothing owed.</summary>
    public static WorkflowTriggerSnapshot Empty => new(0, TimeSpan.Zero);
}

/// <summary>How long to wait before a failed start is retried.</summary>
/// <remarks>
/// An interface, because how long to wait is a deployment's judgement, not this package's. Also, a test that
/// asserts the dispatcher never deletes a failed row should not have to wait for a real backoff.
/// </remarks>
public interface IWorkflowTriggerBackoff
{
    /// <summary>The delay after <paramref name="attempts"/> failed attempts.</summary>
    TimeSpan RetryAfter(int attempts);
}

/// <summary>A delay that doubles after each failed attempt, up to a maximum.</summary>
/// <remarks>
/// Capped rather than unbounded, because an uncapped doubling eventually schedules a retry later than anybody
/// is watching. A trigger that quietly stopped being attempted is worse than one that retries in vain every five
/// minutes, because only the second one is visible in the attempt histogram.
/// </remarks>
internal sealed class ExponentialWorkflowTriggerBackoff(TimeSpan initial, TimeSpan maximum)
    : IWorkflowTriggerBackoff
{
    public TimeSpan RetryAfter(int attempts)
    {
        if (attempts <= 1)
            return initial;

        // Shifting past 30 doubles into overflow, and every value beyond a handful is clamped anyway.
        var doublings = Math.Min(attempts - 1, 30);
        var scaled = initial * Math.Pow(2, doublings);

        return scaled >= maximum ? maximum : scaled;
    }
}
