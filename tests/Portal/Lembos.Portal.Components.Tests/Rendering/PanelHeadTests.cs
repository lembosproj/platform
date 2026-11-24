using Bunit;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The head every list on a detail page shares, drawn as a module's results card head is.</summary>
[TestClass]
public class PanelHeadTests : PortalTestContext
{
    private static RenderFragment Act => builder =>
    {
        builder.OpenElement(0, "button");
        builder.AddAttribute(1, "class", "act");
        builder.CloseElement();
    };

    // Why: a list in a tab and a list in a module are one shape, so the reader finds the count and the acts in one
    // place on either.
    [TestMethod]
    public void TheCount_IsAPill_BeforeTheActs_AtTheEndOfTheLine()
    {
        Render<MudPopoverProvider>();

        var cut = Render<PanelHead>(parameters => parameters
            .Add(head => head.Title, "Members")
            .Add(head => head.Count, 12)
            .Add(head => head.Actions, Act));

        var children = cut.Find(".panel-head").Children.Select(child => child.ClassName).ToList();
        Assert.AreEqual("12", cut.Find(".count-pill").TextContent);
        Assert.IsLessThan(children.IndexOf("act"), children.FindIndex(name => name?.Contains("count-pill") == true));
        Assert.IsLessThan(children.FindIndex(name => name?.Contains("count-pill") == true), children.IndexOf("panel-head-gap"));
    }

    // Why: a list with nothing in it says so itself; a 0 beside its title only repeats it.
    [TestMethod]
    public void AnEmptyList_HasNoCountPill()
    {
        var cut = Render<PanelHead>(parameters => parameters
            .Add(head => head.Title, "Members")
            .Add(head => head.Count, 0));

        Assert.IsEmpty(cut.FindAll(".count-pill"));
    }
}
