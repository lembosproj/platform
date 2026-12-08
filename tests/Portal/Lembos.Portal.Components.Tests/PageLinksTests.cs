using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// Where a cursor-paged list stands, worked out from the server's <c>pageInfo</c>: the page in view, how many pages
/// there are, and the pages near it that the pager can open.
/// </summary>
[TestClass]
public class PageLinksTests
{
    private const int PageSize = 25;

    [TestMethod]
    public void OnPageOne_TheNearbyPagesAreTheOnesAfterIt()
    {
        // Given
        var info = PageInfos.Around([], [2, 3, 4, 5, 6]);

        // When
        var links = PageLinks.From(info, totalCount: 150, PageSize);

        // Then
        Assert.AreEqual(1, links.Current);
        Assert.AreEqual(6, links.Count);
        Assert.AreSequenceEqual([2, 3, 4, 5, 6], [.. links.Nearby.Select(link => link.Number)]);
        Assert.AreEqual(new PageLink(2, After: PageInfos.After(2)), links.To(2));
    }

    // Why: the page in view is not in pageInfo. Read from the wrong neighbour, the pager would mark page 4 or 6 as the
    // one on screen, and a click on the number beside it would open the same rows again.
    [TestMethod]
    public void OnAMiddlePage_ThePageInViewIsTheOneBetweenItsNeighbours()
    {
        // Given
        var info = PageInfos.Around([1, 2, 3, 4], [6, 7, 8, 9, 10]);

        // When
        var links = PageLinks.From(info, totalCount: 500, PageSize);

        // Then
        Assert.AreEqual(5, links.Current);
        Assert.AreEqual(20, links.Count);
        Assert.AreEqual(new PageLink(4, Before: PageInfos.Before(4)), links.To(4));
        Assert.AreEqual(new PageLink(6, After: PageInfos.After(6)), links.To(6));
        Assert.IsNull(links.To(11), "A page past the nearby cursors cannot be opened from here.");
    }

    // Why: page one is the list's own address. Opened by its backward cursor, a link to it would carry a cursor that a
    // row added since would make wrong, and the first page would not show the newest rows.
    [TestMethod]
    public void PageOne_IsOpenedWithoutACursor()
    {
        // Given
        var info = PageInfos.Around([1, 2], [4]);

        // When
        var links = PageLinks.From(info, totalCount: 100, PageSize);

        // Then
        Assert.AreEqual(new PageLink(1), links.To(1));
        Assert.DoesNotContain(1, links.Nearby.Select(link => link.Number).ToList());
    }

    [TestMethod]
    public void OnTheLastPage_ThePageInViewIsTheOneAfterTheNearestBackwardCursor()
    {
        // Given
        var info = PageInfos.Around([1, 2, 3, 4, 5], []);

        // When
        var links = PageLinks.From(info, totalCount: 140, PageSize);

        // Then
        Assert.AreEqual(6, links.Current);
        Assert.AreEqual(6, links.Count);
        Assert.AreSequenceEqual([2, 3, 4, 5], [.. links.Nearby.Select(link => link.Number)]);
    }

    [TestMethod]
    public void AListOfOnePage_HasNothingNearby()
    {
        // Given
        var info = PageInfos.Around([], []);

        // When
        var links = PageLinks.From(info, totalCount: 10, PageSize);

        // Then
        Assert.AreEqual(1, links.Current);
        Assert.AreEqual(1, links.Count);
        Assert.IsEmpty(links.Nearby);
    }

    // Why: a failed or empty read has no pageInfo. The pager must then show nothing rather than a page count from the
    // last read.
    [TestMethod]
    public void NoPageInfo_IsOnePage()
    {
        var links = PageLinks.From(null, totalCount: 300, PageSize);

        Assert.AreSame(PageLinks.None, links);
    }
}
