using Bunit;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>A detail page's tabs: the count beside each label, and the same sections as a dropdown on a phone.</summary>
[TestClass]
public class DetailTabsTests : PortalTestContext
{
    private static RenderFragment Panels => (RenderTreeBuilder builder) =>
    {
        builder.OpenComponent<MudTabPanel>(0);
        builder.AddComponentParameter(1, nameof(MudTabPanel.Text), "Overview");
        builder.CloseComponent();

        builder.OpenComponent<MudTabPanel>(2);
        builder.AddComponentParameter(3, nameof(MudTabPanel.Text), "Members");
        builder.AddComponentParameter(4, nameof(MudTabPanel.Tag), 12);
        builder.CloseComponent();
    };

    private IRenderedComponent<DetailTabs> Open(int index) =>
        Render<DetailTabs>(parameters => parameters
            .Add(tabs => tabs.Index, index)
            .Add(tabs => tabs.ChildContent, Panels));

    // Why: "Members (12)" made the count part of the words, so every label read a different length.
    [TestMethod]
    public void ACount_IsAChipAfterItsLabel_AndNothingIsCountedWhereThereIsNothing()
    {
        var cut = Open(0);

        var tabs = cut.FindAll("[role=tab]");
        Assert.HasCount(2, tabs);
        Assert.IsEmpty(tabs[0].QuerySelectorAll(".tab-count"));
        Assert.AreEqual(", 12", tabs[1].QuerySelector(".tab-count")!.TextContent);
        Assert.DoesNotContain("(", tabs[1].TextContent);
    }

    // Why: on a phone the bar showed two of seven sections; the menu's button draws the open one as its tab is.
    [TestMethod]
    public void ThePhonesMenu_DrawsTheOpenSection_AsItsTabIs()
    {
        var cut = Open(1);

        cut.WaitForAssertion(() =>
            Assert.AreEqual("Section: Members", cut.Find(".section-picker").GetAttribute("aria-label")));
        Assert.AreEqual(", 12", cut.Find(".section-picker .tab-count").TextContent);
    }

    // Why: a tab whose content is read only when opened (Activity, Audit) had no chip until it was opened, so the bar
    // said less on arrival than after a visit.
    [TestMethod]
    public void ATabCountedByARead_HasItsChip_BeforeItIsOpened()
    {
        RenderFragment panels = builder =>
        {
            builder.OpenComponent<MudTabPanel>(0);
            builder.AddComponentParameter(1, nameof(MudTabPanel.Text), "Overview");
            builder.CloseComponent();

            builder.OpenComponent<MudTabPanel>(2);
            builder.AddComponentParameter(3, nameof(MudTabPanel.Text), "Audit");
            builder.AddComponentParameter(4, nameof(MudTabPanel.Tag), new TabCounter(_ => Task.FromResult<int?>(7)));
            builder.CloseComponent();
        };

        var cut = Render<DetailTabs>(parameters => parameters
            .Add(tabs => tabs.Index, 0)
            .Add(tabs => tabs.ChildContent, panels));

        cut.WaitForAssertion(() => Assert.AreEqual(", 7", cut.FindAll("[role=tab]")[1].QuerySelector(".tab-count")!.TextContent));
    }
}
