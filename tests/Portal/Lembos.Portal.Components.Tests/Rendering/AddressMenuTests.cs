using Bunit;
using Lembos.Portal.Components.Shared;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>An address as a chip, which opens a menu to open it in a new tab or copy it whole.</summary>
[TestClass]
public sealed class AddressMenuTests : PortalTestContext
{
    private const string Url = "http://order-api-default.sandbox.northwind.dev.localhost:4480";

    // Why: a long address in a tile wrapped onto three lines, and "url" alone did not say where it goes. The address reads
    // on one chip without its scheme, whole on hover, and is opened or copied whole from the menu.
    [TestMethod]
    public void AnAddress_ShowsWhereItPoints_AndOpensOrCopiesTheWholeAddress()
    {
        // Given
        var module = JSInterop.SetupModule("./_content/Lembos.Portal.Components/js/portal.js");
        module.Setup<bool>("copyText", _ => true).SetResult(true);
        var popovers = Render<MudPopoverProvider>();

        // When
        var cut = Render<AddressMenu>(parameters => parameters
            .Add(menu => menu.Url, Url)
            .Add(menu => menu.Name, "url"));
        cut.Find(".mud-chip").Click();

        // Then
        var chip = cut.Find(".mud-chip");
        Assert.AreEqual("order-api-default.sandbox.northwind.dev.localhost:4480", chip.TextContent.Trim());
        Assert.AreEqual(Url, chip.GetAttribute("title"));

        var open = popovers.WaitForElement("a[href='" + Url + "']");
        Assert.AreEqual("_blank", open.GetAttribute("target"));

        popovers.FindAll(".mud-menu-item").Single(item => item.TextContent.Contains("Copy", StringComparison.Ordinal)).Click();
        Assert.AreEqual(Url, module.VerifyInvoke("copyText").Arguments.Single());
    }

    [TestMethod]
    public void AnAddressOtherThanTheUrl_IsNamedBeforeIt()
    {
        // When
        var cut = Render<AddressMenu>(parameters => parameters
            .Add(menu => menu.Url, "https://console.example.com/admin")
            .Add(menu => menu.Name, "admin"));

        // Then
        Assert.AreEqual("admin · console.example.com/admin", cut.Find(".mud-chip").TextContent.Trim());
    }
}
