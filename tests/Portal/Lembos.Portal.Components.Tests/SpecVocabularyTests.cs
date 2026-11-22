using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Workspace.Specs;

namespace Lembos.Portal.Components.Tests;

/// <summary>How a spec version's parts read, the same on a component's Version tab and a resource's.</summary>
[TestClass]
public class SpecVocabularyTests
{
    // Why: a placement carries an environment id, and a GUID on the page is a fact nobody can use — the page names it
    // where it can and says "one environment" where it cannot.
    [TestMethod]
    public void APlacement_ReadsAsAPlace()
    {
        var environment = Guid.CreateVersion7();
        var entry = Stub.Of<ISpecPlacementFields>(new
        {
            EnvironmentId = environment,
            SlotNames = (IReadOnlyList<string>)["north", "west"]
        });

        Assert.AreEqual("prod-eu · north, west", SpecVocabulary.Placement(entry, id => id == environment ? "prod-eu" : null));
        Assert.AreEqual("one environment · north, west", SpecVocabulary.Placement(entry, _ => null));
    }

    // Why: a resource version that says nothing about retention is protected — reading it as deletable would invite a
    // teardown the domain refuses.
    [TestMethod]
    public void RetentionSayingNothing_ReadsAsProtected()
    {
        Assert.AreEqual("Deletion-protected: it cannot be torn down", SpecVocabulary.Retention(null));
        Assert.AreEqual("May be torn down after a 2-hour grace, snapshot first",
            SpecVocabulary.Retention(Stub.Of<ISpecRetentionFields>(new
            {
                DeletionProtected = false,
                OrphanGrace = (TimeSpan?)TimeSpan.FromHours(2),
                SnapshotBeforeDecommission = true
            })));
    }
}
