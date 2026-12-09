using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Versions;

namespace Lembos.Portal.Components.Tests;

/// <summary>What a withheld Publish says, from the server's reading of a draft (ADR017).</summary>
[TestClass]
public class ReadinessBlockerTests
{
    private sealed record Item(string Section, ReadinessStatus Status, string Note) : IReadinessSectionFields;

    // Why: a refusal is something to fix and a wait is not; naming the wait first sends an author to fix nothing.
    [TestMethod]
    public void ABlockedSection_IsSaidBeforeOneWaiting()
    {
        var blocker = Readiness.Blocker(
        [
            new Item("The artifact", ReadinessStatus.Pending, "Being checked."),
            new Item("Outputs", ReadinessStatus.Blocked, "'host' says nowhere it is read from.")
        ]);

        Assert.AreEqual("Outputs: 'host' says nowhere it is read from.", blocker);
    }

    // Why: the server refuses a draft while a check is outstanding, so the act is withheld too — said as a wait.
    [TestMethod]
    public void AWaitingSection_WithholdsPublish_AsAWait()
    {
        var sections = new[] { new Item("The artifact", ReadinessStatus.Pending, "Being checked.") };

        Assert.StartsWith("Waiting:", Readiness.Blocker(sections));
    }

    [TestMethod]
    public void ACaution_DoesNotWithholdPublish()
    {
        Assert.IsNull(Readiness.Blocker([new Item("Applying it", ReadinessStatus.Caution, "No tool pinned.")]));
        Assert.IsNull(Readiness.Blocker(null));
    }
}
