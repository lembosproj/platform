using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.SeedWork;

[TestClass]
public class EventWordingTests
{
    // Why: a rename within a namespace is the common case, and the namespace repeated on both sides buries the names.
    [TestMethod]
    public void Renamed_WithinANamespace_NamesTheNamesAlone()
    {
        Assert.AreEqual(
            "Renamed from payments to payments-gateway",
            EventWording.Renamed("default/payments", "default/payments-gateway"));
    }

    // Why: a namespace is how an entity passes between teams, so a move has to read as one rather than as a rename to
    // the same name.
    [TestMethod]
    public void Renamed_AcrossNamespaces_SaysItMoved()
    {
        Assert.AreEqual(
            "Moved from namespace team-a to team-b",
            EventWording.Renamed("team-a/payments", "team-b/payments"));
        Assert.AreEqual(
            "Renamed from team-a/payments to team-b/billing",
            EventWording.Renamed("team-a/payments", "team-b/billing"));
    }

    // Why: closed sets arrive as their enum's spelling, and a sentence that reads "InReview" or "git hub app" is the
    // identifier the description exists to replace.
    [TestMethod]
    public void Term_ReadsAClosedSetValueAsWords_AndKeepsNames()
    {
        Assert.AreEqual("in review", EventWording.Term("InReview"));
        Assert.AreEqual("GitHub app", EventWording.Term("GitHubApp"));
        Assert.AreEqual("HTTPS token", EventWording.Term("HttpsToken"));
        Assert.AreEqual("production", EventWording.Term("production"));
    }

    [TestMethod]
    public void Count_WritesWordsUpToNine_AndFiguresFromTen()
    {
        Assert.AreEqual("one approval", EventWording.Count(1, "approval"));
        Assert.AreEqual("no entries", EventWording.Count(0, "entry", "entries"));
        Assert.AreEqual("12,000 entries", EventWording.Count(12_000, "entry", "entries"));
    }

    // Why: a set replaced whole is read as what it gained and lost; both sets in full make the reader diff them.
    [TestMethod]
    public void Delta_SaysWhatCameAndWent()
    {
        Assert.AreEqual(
            "Tags changed: added pci; removed legacy",
            EventWording.Delta("Tags", ["payments", "legacy"], ["payments", "pci"]));
        Assert.AreEqual("Tags cleared; there were two", EventWording.Delta("Tags", ["a", "b"], []));
    }

    [TestMethod]
    public void List_NamesThreeAndCountsTheRest()
    {
        Assert.AreEqual("a, b and c", EventWording.List(["a", "b", "c"]));
        Assert.AreEqual("a, b, c and 2 more", EventWording.List(["a", "b", "c", "d", "e"]));
        Assert.AreEqual("none", EventWording.List([]));
    }

    // Why: a reason is a person's own words; recasing it would bend the names it carries, and a full stop inside the
    // entry's sentence would end it early.
    [TestMethod]
    public void Because_AppendsTheReasonAsItWasGiven()
    {
        Assert.AreEqual(
            "Archived: superseded by the shared gateway",
            EventWording.Because("Archived", "superseded by the shared gateway."));
        Assert.AreEqual("Archived", EventWording.Because("Archived", "  "));
    }

    // Why: a tool's error arrives as pages of output, and the entry's sentence has 512 characters for all of it.
    [TestMethod]
    public void Excerpt_KeepsTheFirstLine_CutToFit()
    {
        Assert.AreEqual("Error: state locked", EventWording.Excerpt("Error: state locked\n  at line 3\n"));
        Assert.HasCount(200, EventWording.Excerpt(new string('x', 900)));
    }

    // Why: a placement's states render with version references and inputs as written. The sentence says which parts
    // moved — the reader's question — and names none of the ids those parts carry.
    [TestMethod]
    public void APlacementsStateChange_NamesWhatMoved_AndNoReference()
    {
        var blueprint = $"blueprint-version:{Guid.CreateVersion7()}";
        var before = $"blueprint={blueprint}, artifact=artifact:{Guid.CreateVersion7()}, inputs={{\"replicas\":2}}";
        var after = $"blueprint={blueprint}, artifact=artifact:{Guid.CreateVersion7()}, inputs={{\"replicas\":3}}";

        var changed = new Domain.Aggregates.Delivery.Instances.WorkloadInstanceDesiredStateChangedDomainEvent(
            Guid.CreateVersion7(), "component:x", Guid.CreateVersion7(), "blue", before, after).Describe();
        var drifted = new Domain.Aggregates.Delivery.Instances.WorkloadInstanceDriftDetectedDomainEvent(
            Guid.CreateVersion7(), "component:x", Guid.CreateVersion7(), "blue", Guid.CreateVersion7(), 2).Describe();

        Assert.AreEqual("Desired state in slot blue changed: new build and inputs", changed);
        Assert.AreEqual("Drift found in slot blue: 2 resources changed outside Lembos", drifted);
    }
}
