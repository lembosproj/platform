using Bunit;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The act at the head of a list: its name over the whole list, its icon alone beside an open item.</summary>
[TestClass]
public class ListHeadButtonTests : PortalTestContext
{
    private IRenderedComponent<MudPopoverProvider>? _popovers;

    // Why: beside an open item the list is a narrow column, where the name broke over two lines and stood taller than
    // the head. Drawn as an icon there, it must still say its name to a screen reader, or the act has none.
    [TestMethod]
    public void BesideAnOpenItem_TheButtonIsItsIcon_WithItsNameForAScreenReader()
    {
        _popovers ??= Render<MudPopoverProvider>();

        var overTheList = Render<ListHeadButton>(parameters => parameters.Add(button => button.Label, "New release"));
        var besideAnItem = Render<CascadingValue<bool>>(parameters => parameters
            .Add(value => value.Name, ListHeadButton.BesideDetailsValue)
            .Add(value => value.Value, true)
            .AddChildContent<ListHeadButton>(button => button.Add(head => head.Label, "New release")));

        Assert.AreEqual("New release", overTheList.Find(".list-head-button button").TextContent.Trim());
        Assert.AreEqual("New release", besideAnItem.Find("button").GetAttribute("aria-label"));
        Assert.IsEmpty(besideAnItem.FindAll(".list-head-button"));
    }
}
