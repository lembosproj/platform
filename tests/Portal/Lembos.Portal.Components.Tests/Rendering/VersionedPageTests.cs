using Bunit;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The version in view lives in the URL, and a stale one falls back to something real (ADR017).
/// </summary>
[TestClass]
public class VersionedPageTests : PortalTestContext
{
    private static readonly IReadOnlyList<ProbeVersion> Versions =
    [
        new("2.1.0-rc1", "Draft", InForce: false),
        new("2.0.0", "Published", InForce: true),
        new("1.0.0", "Withdrawn", InForce: false)
    ];

    private IRenderedComponent<ProbeVersionedPage> Open(string query = "", IReadOnlyList<ProbeVersion>? versions = null)
    {
        Navigation.NavigateTo($"platform/blueprints/0198a0e4-0000-7000-8000-000000000003{query}");
        return Render<ProbeVersionedPage>(parameters => parameters
            .Add(page => page.Given, versions ?? Versions)
            .Add(page => page.Id, Guid.Parse("0198a0e4-0000-7000-8000-000000000003")));
    }

    [TestMethod]
    public void TheVersionNamedInTheUrl_IsTheOneInView()
    {
        var cut = Open("?tab=versions&version=1.0.0");

        Assert.AreEqual("1.0.0", cut.Instance.InView?.Tag);
    }

    // Why: a link to a version that has gone should land on what is current, not on an empty tab that reads as
    // a broken page.
    [TestMethod]
    public void AStaleVersion_FallsBackToTheOneInForce()
    {
        var cut = Open("?version=0.9.0");

        Assert.AreEqual("2.0.0", cut.Instance.InView?.Tag);
    }

    [TestMethod]
    public void WithNoneInForce_ItFallsBackToTheNewest()
    {
        var cut = Open(versions: [new ProbeVersion("3.0.0", "Draft", false), new ProbeVersion("2.0.0", "Deprecated", false)]);

        Assert.AreEqual("3.0.0", cut.Instance.InView?.Tag);
    }

    // Why: a version row is a link rather than a click handler so it can be middle-clicked and pasted into a
    // review — which only works if the address lands on the versions tab.
    [TestMethod]
    public void AVersionLink_OpensTheVersionsTabOnThatVersion()
    {
        var cut = Open();

        Assert.AreEqual(
            "/platform/blueprints/0198a0e4-0000-7000-8000-000000000003?tab=versions&version=2.1.0-rc1",
            cut.Instance.Href("2.1.0-rc1"));
    }

    [TestMethod]
    public void ChoosingAVersion_WritesItToTheUrl()
    {
        var cut = Open("?tab=versions");

        cut.InvokeAsync(() => cut.Instance.Choose("1.0.0"));

        cut.WaitForAssertion(() => Assert.AreEqual("1.0.0", cut.Find("output").TextContent));
        Assert.AreEqual("tab=versions&version=1.0.0", Query);
    }

    [TestMethod]
    public void TheSwitcher_ListsEveryVersion_WithItsStatus_AndMarksTheOneInForce()
    {
        var cut = Open();

        var options = cut.Instance.Options;

        Assert.AreSequenceEqual(["2.1.0-rc1", "2.0.0", "1.0.0"], [.. options.Select(option => option.Value)]);
        Assert.AreEqual("Withdrawn", options[2].Status);
        Assert.AreEqual("in force", options[1].Detail);
        Assert.IsNull(options[0].Detail);
    }

    // Why: the tab opens on the table of every version, the way Activity opens on its releases — nothing is opened
    // for the reader, the act that adds a version heads the list, and each row says enough to tell it apart.
    [TestMethod]
    public void VersionSwitcher_OpensOnTheTable_WithTheNewVersionActAtItsHead()
    {
        var cut = Render<VersionSwitcher>(parameters => parameters
            .Add(switcher => switcher.Options,
            [
                new SwitchOption<string>("1.0.0", "1.0.0", "Published", "in force",
                    Notes: "The September build.", Summary: "blueprint 2.1.0 · 3 environments")
            ])
            .Add(switcher => switcher.Selected, "1.0.0")
            .Add(switcher => switcher.Actions, "<button class=\"new\">New version</button>")
            .Add(switcher => switcher.ChildContent, "<p id=\"version\">the version</p>"));

        Assert.HasCount(1, cut.FindAll(".versions-head button.new"));
        Assert.Contains("in force", cut.Markup);
        Assert.AreEqual("The September build.", cut.Find(".versions-row-notes").TextContent);
        Assert.AreEqual("blueprint 2.1.0 · 3 environments", cut.Find(".versions-row-summary").TextContent);
        Assert.IsEmpty(cut.FindAll("#version"));
    }

    // Why: picking a row opens it beside the list, and picking the open row again leaves it open, as a workflow's row
    // does. A click on the row a reader is reading must not take the version away; only the close button does.
    [TestMethod]
    public void VersionSwitcher_OpensARow_AndOnlyTheCloseButtonClosesIt()
    {
        string? picked = null;
        var closed = false;

        var cut = Render<VersionSwitcher>(parameters => parameters
            .Add(switcher => switcher.Options, [new SwitchOption<string>("1.0.0", "1.0.0"), new SwitchOption<string>("2.0.0", "2.0.0")])
            .Add(switcher => switcher.Selected, "1.0.0")
            .Add(switcher => switcher.Open, true)
            .Add(switcher => switcher.SelectedChanged, tag => picked = tag)
            .Add(switcher => switcher.OnClose, () => closed = true)
            .Add(switcher => switcher.ChildContent, "<p id=\"version\">the version</p>"));

        Assert.HasCount(1, cut.FindAll("#version"));

        cut.FindAll(".versions-row-main")[0].Click();
        Assert.IsNull(picked);
        Assert.IsFalse(closed);

        cut.FindAll(".versions-row-main")[1].Click();
        Assert.AreEqual("2.0.0", picked);

        cut.Find(".versions-close button").Click();
        Assert.IsTrue(closed);
    }
}
