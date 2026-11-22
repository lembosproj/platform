using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;

namespace Lembos.Platform.Worker.Tests.Workflows.DirectorySync;

/// <summary>
/// What the sync refuses to believe.
/// </summary>
/// <remarks>
/// The most dangerous thing this platform can do automatically is retire people. A directory read that
/// returns a partial page, an expired credential, or an organisation rename all look identical to everyone
/// resigning at once — and archiving is undone by hand, one principal at a time. These are the assertions
/// that stop a bad read becoming an outage.
/// </remarks>
[TestClass]
public class DeprovisioningGuardTests
{
    private static readonly DeprovisioningGuardConfig Guard = new();

    // Why: the signature of an auth failure or a truncated response. An organisation does not empty itself,
    // and believing that it did would archive every principal on the platform in one run.
    [TestMethod]
    public void AnEmptySnapshotAgainstAPopulatedRosterIsNeverBelieved()
    {
        Assert.IsFalse(Guard.Permits(knownCount: 50, leaverCount: 50));
        Assert.IsFalse(Guard.Permits(knownCount: 3, leaverCount: 3));
    }

    // Why: the ordinary case has to keep working, or the guard is just a way of never deprovisioning —
    // which would leave the gap that self-registration already had.
    [TestMethod]
    public void AnOrdinaryDepartureIsPermitted()
    {
        Assert.IsTrue(Guard.Permits(knownCount: 50, leaverCount: 1));
        Assert.IsTrue(Guard.Permits(knownCount: 50, leaverCount: 5));
    }

    // Why: a mass departure is possible but is far more often a bad read, and the cost of the two mistakes
    // is asymmetric — a delayed archive is a ticket, an erroneous one is fifty of them.
    [TestMethod]
    public void AnImplausibleShareIsRefused()
    {
        Assert.IsFalse(Guard.Permits(knownCount: 100, leaverCount: 30));
        Assert.IsFalse(Guard.Permits(knownCount: 50, leaverCount: 6));
    }

    // Why: on a small roster a ratio is meaningless — 20% of four people is less than one — so the absolute
    // ceiling is what protects a young installation.
    [TestMethod]
    public void ASmallRosterIsGovernedByTheAbsoluteCeiling()
    {
        Assert.IsTrue(Guard.Permits(knownCount: 4, leaverCount: 2));
        Assert.IsFalse(Guard.Permits(knownCount: 8, leaverCount: 7));
    }

    // Why: nothing to do must never be mistaken for something suspicious, or a steady-state platform would
    // log a refusal on every single run and train everyone to ignore it.
    [TestMethod]
    public void NoDeparturesIsAlwaysPermitted()
    {
        Assert.IsTrue(Guard.Permits(knownCount: 0, leaverCount: 0));
        Assert.IsTrue(Guard.Permits(knownCount: 500, leaverCount: 0));
    }
}
