using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// How the tool-version picker narrows a release list to what was typed.
/// </summary>
[TestClass]
public class ToolReleasesTests
{
    private static readonly IReadOnlyList<string> Releases = ["1.10.1", "1.10.0", "1.9.8", "1.9.5", "0.19.0", "0.1.9"];

    // Why: somebody typing "1.9" is asking for the 1.9 line. Ranking by containment alone would put 0.1.9
    // beside it, and a picker whose first offer is the wrong line gets a wrong pin selected by habit.
    [TestMethod]
    public void APrefixMatch_ComesBeforeAContainedMatch()
    {
        var matches = ToolReleases.Matching(Releases, "1.9").ToList();

        CollectionAssert.AreEqual(new[] { "1.9.8", "1.9.5", "0.1.9" }, matches);
    }

    // Why: a leading "v" is how the publisher names the tag, not how the platform pins it; typing it should
    // not empty the list.
    [TestMethod]
    public void ALeadingV_IsIgnored()
    {
        var matches = ToolReleases.Matching(Releases, "v1.10").ToList();

        CollectionAssert.AreEqual(new[] { "1.10.1", "1.10.0" }, matches);
    }

    // Why: with nothing typed the picker opens on the whole list, newest first — that is the browse case.
    [TestMethod]
    public void NothingTyped_OffersEverythingInOrder()
    {
        var matches = ToolReleases.Matching(Releases, "  ").ToList();

        CollectionAssert.AreEqual(Releases.ToList(), matches);
    }

    // Why: no list — the index was unreachable, or the tool has none — must offer nothing rather than fail,
    // because the field then takes free text and says why.
    [TestMethod]
    public void NoList_OffersNothing()
    {
        Assert.IsEmpty(ToolReleases.Matching(null, "1"));
        Assert.IsEmpty(ToolReleases.Matching([], "1"));
    }
}
