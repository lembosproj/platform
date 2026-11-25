using Bunit;
using Lembos.Components.Layout;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Sections;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The headings and regions a detail page is read by, with a screen reader as much as with eyes.</summary>
[TestClass]
public class PageStructureTests : PortalTestContext
{
    private static RenderFragment Chip(string text) => (RenderTreeBuilder builder) =>
    {
        builder.OpenElement(0, "span");
        builder.AddAttribute(1, "class", "chip");
        builder.AddContent(2, text);
        builder.CloseElement();
    };

    // Why: the title was an h6 and the page's only heading, so a screen reader had no heading to start from and the
    // router's focus after a navigation (FocusOnNavigate, on h1) found nothing.
    [TestMethod]
    public void ThePageHeader_IsTheH1_WithItsChipsOnTheTitlesLine()
    {
        var cut = Render<PageHeader>(parameters => parameters
            .Add(header => header.Title, "checkout/cart-service")
            .Add(header => header.Chips, Chip("production")));

        Assert.AreEqual("checkout/cart-service", cut.Find("h1").TextContent);
        Assert.AreEqual("production", cut.Find(".page-header-title .chip").TextContent);
    }

    [TestMethod]
    public void ACardsTitle_IsAnH2()
    {
        var cut = Render<DetailCard>(parameters => parameters.Add(card => card.Title, "Details"));

        Assert.AreEqual("Details", cut.Find("h2").TextContent);
    }

    // Why: a row of figures with no name reads as a run of unrelated links.
    [TestMethod]
    public void TheBand_IsACardWithAHeading_OnTheOverview()
    {
        var cut = Render(builder =>
        {
            builder.OpenComponent<SectionOutlet>(0);
            builder.AddComponentParameter(1, nameof(SectionOutlet.SectionName), StatusBand.OverviewSection);
            builder.CloseComponent();
            builder.OpenComponent<StatusBand>(2);
            builder.AddComponentParameter(3, nameof(StatusBand.ChildContent), Figure("Placed", Color.Default));
            builder.CloseComponent();
        });

        Assert.AreEqual("At a glance", cut.Find("h2").TextContent);
        Assert.HasCount(1, cut.FindAll(".detail-card .status-band"));
    }

    private static RenderFragment Figure(string label, Color tone) => builder =>
    {
        builder.OpenComponent<StatFigure>(0);
        builder.AddComponentParameter(1, nameof(StatFigure.Label), label);
        builder.AddComponentParameter(2, nameof(StatFigure.Value), "1");
        builder.AddComponentParameter(3, nameof(StatFigure.Tone), tone);
        builder.CloseComponent();
    };
}
