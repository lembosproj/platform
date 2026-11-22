using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>One page of a list made of several kinds, each its own paged query.</summary>
[TestClass]
public class MultiTypePageTests
{
    private static readonly IReadOnlyList<(EntityType Type, int Total)> System =
    [
        (EntityTypes.Components, 20),
        (EntityTypes.Apis, 0),
        (EntityTypes.Resources, 12)
    ];

    // Why: a page that straddles two kinds is the end of one query and the start of the next. Asking the second
    // from zero again would repeat rows; asking it from the page's own offset would skip them.
    [TestMethod]
    public void APageAcrossTwoTypes_TakesTheEndOfOneAndTheStartOfTheNext()
    {
        var slices = MultiTypePage.Of(System, CatalogEntryTable.AllTypes, page: 2, size: 15);

        Assert.AreSequenceEqual(
            [
                new MultiTypePage.Slice(EntityTypes.Components, 15, 5),
                new MultiTypePage.Slice(EntityTypes.Resources, 0, 10)
            ],
            [.. slices]);
    }

    // Why: a page past the first kind is fetched from the second alone, without fetching what comes before it.
    [TestMethod]
    public void APagePastAType_StartsInTheNextAtTheRemainingOffset()
    {
        var slices = MultiTypePage.Of(System, CatalogEntryTable.AllTypes, page: 3, size: 15);

        Assert.AreSequenceEqual([new MultiTypePage.Slice(EntityTypes.Resources, 10, 2)], [.. slices]);
    }

    // Why: with a kind chosen, page two is page two of that kind — not of everything, which would start partway
    // through another kind's rows.
    [TestMethod]
    public void AChosenType_PagesThatTypeAlone()
    {
        var slices = MultiTypePage.Of(System, EntityTypes.Resources.Slug, page: 1, size: 10);

        Assert.AreSequenceEqual([new MultiTypePage.Slice(EntityTypes.Resources, 0, 10)], [.. slices]);
    }

    // Why: a stale page number — the list shrank since the link was made — asks for nothing rather than for rows
    // past the end of every query.
    [TestMethod]
    public void APagePastTheEnd_AsksForNothing()
    {
        Assert.IsEmpty(MultiTypePage.Of(System, CatalogEntryTable.AllTypes, page: 4, size: 15));
    }
}
