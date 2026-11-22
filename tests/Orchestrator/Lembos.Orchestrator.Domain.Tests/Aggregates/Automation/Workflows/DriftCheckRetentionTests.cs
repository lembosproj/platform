using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Automation.Workflows;

/// <summary>Which drift checks an instance keeps (ADR005), and which retention removes.</summary>
[TestClass]
public class DriftCheckRetentionTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);

    private static DriftCheckRetention.Check Check(int hour, bool ended = true) =>
        new(Guid.CreateVersion7(), [Guid.CreateVersion7()], Start.AddHours(hour), ended);

    // Why: the sweep checks every few hours and nearly every check finds what the one before it found. Kept whole, an
    // instance's Activity would list hundreds a year saying the same; its latest few show the rhythm.
    [TestMethod]
    public void TheLatestThree_AreKept_AndOlderOnesGo_OldestFirst()
    {
        // Given
        var checks = Enumerable.Range(0, 6).Select(hour => Check(hour)).ToList();

        // When
        var removed = DriftCheckRetention.Removed(checks, new HashSet<Guid>(), current: null);

        // Then
        Assert.AreSequenceEqual([checks[0], checks[1], checks[2]], removed.ToList());
    }

    // Why: a notification, a webhook and the audit trail link to the check that told of drift, and the instance's page
    // shows the report behind its current finding. Removed, each would lead nowhere.
    [TestMethod]
    public void ACheckThatToldOfDrift_AndTheOneBehindTheCurrentFinding_AreKept()
    {
        // Given
        var checks = Enumerable.Range(0, 6).Select(hour => Check(hour)).ToList();
        var told = new HashSet<Guid> { checks[0].GroupExecutionIds.Single() };
        var current = checks[1].GroupExecutionIds.Single();

        // When
        var removed = DriftCheckRetention.Removed(checks, told, current);

        // Then
        Assert.AreSequenceEqual([checks[2]], removed.ToList());
    }

    // Why: a check still running is not history yet; removing it would pull its workflow out from under its steps.
    [TestMethod]
    public void ACheckStillRunning_IsNeverRemoved()
    {
        // Given
        List<DriftCheckRetention.Check> checks = [Check(0, ended: false), .. Enumerable.Range(1, 4).Select(hour => Check(hour))];

        // When
        var removed = DriftCheckRetention.Removed(checks, new HashSet<Guid>(), current: null);

        // Then
        Assert.AreSequenceEqual([checks[1]], removed.ToList());
    }
}
