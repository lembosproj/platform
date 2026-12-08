using Bunit;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The pager of a list read by cursor: page one, the pages near the one in view, and a step either way.
/// </summary>
[TestClass]
public class CursorPagerTests : PortalTestContext
{
    private PageLink? _clicked;

    private IRenderedComponent<CursorPager> Pager(PageLinks links) =>
        Render<CursorPager>(parameters => parameters
            .Add(pager => pager.Links, links)
            .Add(pager => pager.LinkClicked, link => _clicked = link));

    /// <summary>Page 8 of 20, with the five pages either side of it.</summary>
    private static PageLinks PageEightOfTwenty =>
        PageLinks.From(PageInfos.Around([3, 4, 5, 6, 7], [9, 10, 11, 12, 13]), totalCount: 500, pageSize: 25);

    /// <summary>What the full pager shows, in order: each number, and "…" where pages are left out.</summary>
    private static IReadOnlyList<string> Shown(IRenderedComponent<CursorPager> cut) =>
        [.. cut.FindAll(".pager-full .pager-number, .pager-full .pager-gap").Select(item => item.TextContent.Trim())];

    // Why: a pager showing "1" on its own is a control that cannot do anything, and it spends a line under every list.
    [TestMethod]
    public void OnePage_RendersNothing()
    {
        var cut = Pager(PageLinks.None);

        Assert.IsEmpty(cut.FindAll("nav"));
    }

    [TestMethod]
    public void ThePageInView_IsMarkedAsTheCurrentPage()
    {
        var cut = Pager(PageEightOfTwenty);

        var current = cut.FindAll(".pager-full [aria-current=page]");
        Assert.HasCount(1, current);
        Assert.AreEqual("8", current[0].TextContent.Trim());
    }

    // Why: a cursor cannot open a far page. The numbers stop where the nearby cursors stop, and an ellipsis says that
    // there are pages the pager leaves out, on either side, rather than a list that seems to end at page 13.
    [TestMethod]
    public void PageOne_AndTheNearbyPages_AreShown_WithAnEllipsisWherePagesAreLeftOut()
    {
        var cut = Pager(PageEightOfTwenty);

        Assert.AreSequenceEqual(
            ["1", "…", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "…"],
            Shown(cut));
    }

    [TestMethod]
    public void NoEllipsis_WhereNoPageIsLeftOut()
    {
        var cut = Pager(PageLinks.From(PageInfos.Around([], [2, 3]), totalCount: 75, pageSize: 25));

        Assert.AreSequenceEqual(["1", "2", "3"], Shown(cut));
    }

    [TestMethod]
    public void ClickingANumber_OpensThatPagesLink()
    {
        var cut = Pager(PageEightOfTwenty);

        cut.Find("button[aria-label='Page 11']").Click();

        Assert.AreEqual(new PageLink(11, After: PageInfos.After(11)), _clicked);
    }

    // Why: page one is the list's own address. Opened through a cursor, it would hide the rows added since.
    [TestMethod]
    public void ClickingPageOne_OpensItWithoutACursor()
    {
        var cut = Pager(PageEightOfTwenty);

        cut.Find("button[aria-label='Page 1']").Click();

        Assert.AreEqual(new PageLink(1), _clicked);
    }

    [TestMethod]
    public void TheSteps_OpenThePagesEitherSide()
    {
        var cut = Pager(PageEightOfTwenty);

        cut.Find(".pager-full button[aria-label='Previous page']").Click();
        Assert.AreEqual(new PageLink(7, Before: PageInfos.Before(7)), _clicked);

        cut.Find(".pager-full button[aria-label='Next page']").Click();
        Assert.AreEqual(new PageLink(9, After: PageInfos.After(9)), _clicked);
    }
}
