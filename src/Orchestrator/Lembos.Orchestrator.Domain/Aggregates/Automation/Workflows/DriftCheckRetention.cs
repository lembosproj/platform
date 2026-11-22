namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Which drift checks are kept (ADR005): a placement's latest <see cref="LatestKept"/>, every check that told of drift,
/// and the check behind the placement's current finding. Every other check that has ended goes.
/// </summary>
public static class DriftCheckRetention
{
    public const int LatestKept = 3;

    /// <summary>Why a drift check is no longer kept, for a link that leads to one.</summary>
    public const string Why =
        "An instance keeps its latest three drift checks, each check that found new drift, and the check behind what its "
        + "page shows. This one found nothing new, so it was removed.";

    /// <summary>One drift check at a placement, as retention weighs it.</summary>
    /// <param name="GroupExecutionIds">
    /// Its group executions, one per attempt, named by a finding or drift event.
    /// </param>
    /// <param name="Ended">Whether its latest attempt has ended; one still running is never removed.</param>
    public sealed record Check(Guid WorkflowId, IReadOnlyCollection<Guid> GroupExecutionIds, DateTimeOffset MadeAt, bool Ended);

    /// <summary>The checks at one placement that go, oldest first.</summary>
    /// <param name="told">The group executions of the checks that told of drift.</param>
    /// <param name="current">The group execution behind the placement's current finding, where it has one.</param>
    public static IReadOnlyList<Check> Removed(IEnumerable<Check> checks, IReadOnlySet<Guid> told, Guid? current) =>
    [
        .. checks
            .OrderByDescending(check => check.MadeAt)
            .ThenByDescending(check => check.WorkflowId)
            .Skip(LatestKept)
            .Where(check => check.Ended
                            && !check.GroupExecutionIds.Any(told.Contains)
                            && (current is not { } finding || !check.GroupExecutionIds.Contains(finding)))
            .OrderBy(check => check.MadeAt)
    ];
}
