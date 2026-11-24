using Bunit;
using Lembos.Portal.Components.Shared;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>A list's act: an icon at the end of its head, named by its tooltip, as on a module's results card.</summary>
[TestClass]
public class ListHeadButtonTests : PortalTestContext
{
    // Why: drawn as an icon where room is short, the act shows no words; without its label as its accessible name a
    // screen reader announces a nameless button. Its words, shown only where the screen is wide, are the verb alone:
    // the list it heads already says what it adds to.
    [TestMethod]
    public void TheAct_IsNamedForAScreenReader_AndItsWordsAreItsVerb()
    {
        Render<MudPopoverProvider>();

        var cut = Render<ListHeadButton>(parameters => parameters.Add(button => button.Label, "New release"));

        Assert.AreEqual("New release", cut.Find("button").GetAttribute("aria-label"));
        Assert.AreEqual("New", cut.Find("button .list-head-button-label").TextContent.Trim());
    }

    // Why: an act the server would refuse is never offered; a reader without the permission sees no button at all.
    [TestMethod]
    public void WithoutItsPermission_TheActIsNotOffered()
    {
        var cut = Render<ListHeadButton>(parameters => parameters
            .Add(button => button.Label, "Add member")
            .Add(button => button.Permission, "organization:groups:manage"));

        Assert.IsEmpty(cut.FindAll("button"));
    }
}
