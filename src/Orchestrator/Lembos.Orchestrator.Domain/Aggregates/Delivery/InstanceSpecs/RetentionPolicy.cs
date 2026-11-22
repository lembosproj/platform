using Lembos.Core;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>
/// What may be done to a resource's realisation once intent stops naming it.
/// </summary>
/// <remarks>
/// Components carry none: stopping a component destroys nothing, and a protection set on one would read as a
/// guarantee the platform is not making (see ADR005).
/// </remarks>
public sealed class RetentionPolicy : ValueObject
{
    /// <summary>
    /// The safe default: a resource whose spec has never considered deletion does not authorise one.
    /// </summary>
    public static RetentionPolicy Protected => new(true, null, false);

    /// <summary>
    /// Whether the realisation may not be destroyed at all. A teardown of a protected instance is refused, and a
    /// release keeps it and says so.
    /// </summary>
    public bool DeletionProtected { get; private set; }

    /// <summary>
    /// How long a realisation is kept after intent stops naming it, so a placement removed by mistake can be recovered.
    /// Null means no grace is declared.
    /// </summary>
    public TimeSpan? OrphanGrace { get; private set; }

    /// <summary>
    /// Whether a snapshot must complete before a teardown may start. The blueprint takes the snapshot, not the
    /// platform.
    /// </summary>
    public bool SnapshotBeforeDecommission { get; private set; }

    // EF Core
    private RetentionPolicy() { }

    /// <summary>
    /// A separate copy: the policy is stored as its version's own columns, so each version needs its own.
    /// </summary>
    internal RetentionPolicy Copy() => new(DeletionProtected, OrphanGrace, SnapshotBeforeDecommission);

    public RetentionPolicy(
        bool deletionProtected,
        TimeSpan? orphanGrace,
        bool snapshotBeforeDecommission)
    {
        if (orphanGrace is { } grace && grace <= TimeSpan.Zero)
        {
            throw new OrchestratorDomainException(
                "An orphan grace period must be positive. Declare none rather than zero — zero reads " +
                "as a considered decision to delete immediately, which is not what an omitted value means.");
        }

        DeletionProtected = deletionProtected;
        OrphanGrace = orphanGrace;
        SnapshotBeforeDecommission = snapshotBeforeDecommission;
    }

    public bool PermitsDecommission => !DeletionProtected;

    /// <summary>A grace as people say it: "10-minute", "2-hour", "1.5-day".</summary>
    public static string GraceInWords(TimeSpan grace) =>
        grace.TotalDays >= 1 ? $"{grace.TotalDays:0.#}-day"
        : grace.TotalHours >= 1 ? $"{grace.TotalHours:0.#}-hour"
        : $"{grace.TotalMinutes:0}-minute";

    /// <remarks>
    /// Read by people, in a drain plan's reasons: "deletable after a 10-minute grace, snapshot first".
    /// </remarks>
    public override string ToString() => DeletionProtected
        ? "protected"
        : $"deletable{(OrphanGrace is { } grace ? $" after {Article.Before(GraceInWords(grace))} grace" : string.Empty)}"
          + (SnapshotBeforeDecommission ? ", snapshot first" : string.Empty);

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return DeletionProtected;
        yield return OrphanGrace;
        yield return SnapshotBeforeDecommission;
    }
}
