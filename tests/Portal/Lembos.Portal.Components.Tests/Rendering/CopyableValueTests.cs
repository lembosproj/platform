using Bunit;
using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>A value read by machines more than people: shortened, whole on hover, copied whole.</summary>
[TestClass]
public sealed class CopyableValueTests : PortalTestContext
{
    private const string Digest = "sha256:c2cff00b59d5489b950f272e4ac8abe3c83ff916e8cddba2c732c3f5f1c8f137";

    // Why: a 64-character digest wrapped across four lines of a tile was neither readable nor comparable by eye. Shown
    // short, it must still be whole where a reader takes it from: on hover, and in what the button copies.
    [TestMethod]
    public void AValue_IsShownShort_WholeOnHover_AndCopiedWhole()
    {
        // Given
        var module = JSInterop.SetupModule("./_content/Lembos.Portal.Components/js/portal.js");
        module.Setup<bool>("copyText", _ => true).SetResult(true);

        // When
        var cut = Render<CopyableValue>(parameters => parameters
            .Add(value => value.Value, Digest)
            .Add(value => value.Shown, "sha256:c2cff0…f137")
            .Add(value => value.Label, "the digest"));
        cut.Find("button").Click();

        // Then
        Assert.AreEqual("sha256:c2cff0…f137", cut.Find("code").TextContent);
        Assert.AreEqual(Digest, cut.Find(".copyable").GetAttribute("title"));
        Assert.AreEqual(Digest, module.VerifyInvoke("copyText").Arguments.Single());
        Assert.AreEqual("Copy the digest", cut.Find("button").GetAttribute("aria-label"));
    }

    // Why: a commit has a page of its own on its source host; there the value is a link as well as copyable.
    [TestMethod]
    public void AValueWithAPage_LinksIt()
    {
        // When
        var cut = Render<CopyableValue>(parameters => parameters
            .Add(value => value.Value, "bc7f729")
            .Add(value => value.Href, "https://github.com/lembosproj/northwind/commit/bc7f729"));

        // Then
        var link = cut.Find("a.copyable-text");
        Assert.AreEqual("https://github.com/lembosproj/northwind/commit/bc7f729", link.GetAttribute("href"));
        Assert.AreEqual("noopener noreferrer", link.GetAttribute("rel"));
    }
}
