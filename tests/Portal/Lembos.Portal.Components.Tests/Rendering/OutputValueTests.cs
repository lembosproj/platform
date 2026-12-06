using Bunit;
using Lembos.Portal.Components.Shared.Releases;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// One output's value: a list or a map by its items or entries, as a spec's values read; anything else as text, cut
/// when it is long; masked until revealed when the module marked it sensitive.
/// </summary>
[TestClass]
public sealed class OutputValueTests : PortalTestContext
{
    // Why: as one line of JSON, a subnet list's last id fell past the cell's edge, and its quotes and commas were
    // read as part of each id.
    [TestMethod]
    public void AList_ReadsAsItsItems()
    {
        // When
        var cut = Render<OutputValue>(parameters => parameters
            .Add(value => value.Json, """["subnet-5282625c","subnet-56ddaa19","subnet-6098cf88"]"""));

        // Then
        Assert.AreEqual("3 items", cut.Find(".output-collection .mud-typography-caption").TextContent);
        CollectionAssert.AreEqual(new[] { "#1", "#2", "#3" }, Labels(cut));
        CollectionAssert.AreEqual(new[] { "subnet-5282625c", "subnet-56ddaa19", "subnet-6098cf88" }, Values(cut));
    }

    [TestMethod]
    public void AMap_ReadsAsItsEntries_UnderTheirKeys()
    {
        // When
        var cut = Render<OutputValue>(parameters => parameters
            .Add(value => value.Json, """
                {"aws-load-balancer-controller":"arn:aws:iam::000000000000:role/northwind-prod-aws-load-balancer-controller",
                 "external-dns":"arn:aws:iam::000000000000:role/northwind-prod-external-dns"}
                """));

        // Then
        Assert.AreEqual("2 entries", cut.Find(".output-collection .mud-typography-caption").TextContent);
        CollectionAssert.AreEqual(new[] { "aws-load-balancer-controller", "external-dns" }, Labels(cut));

        // An ARN reads whole: that is what a reader copies.
        Assert.AreEqual("arn:aws:iam::000000000000:role/northwind-prod-aws-load-balancer-controller", Values(cut)[0]);
    }

    [TestMethod]
    public void AMapInsideAList_OpensAndClosesOnItsOwn()
    {
        // Given
        var cut = Render<OutputValue>(parameters => parameters
            .Add(value => value.Json, """[{"name":"web","port":443}]"""));

        // When
        cut.Find("button[aria-label='Hide the entries']").Click();

        // Then
        Assert.AreEqual("2 entries", cut.FindAll(".output-collection .mud-typography-caption")[1].TextContent);
        Assert.IsEmpty(cut.FindAll(".output-collection .output-collection .output-entries"));
        Assert.AreEqual("#1", Labels(cut).Single());
    }

    [TestMethod]
    public void AnEmptyList_SaysSo()
    {
        // When
        var cut = Render<OutputValue>(parameters => parameters.Add(value => value.Json, "[]"));

        // Then
        Assert.AreEqual("No items", cut.Find(".output-collection").TextContent.Trim());
        Assert.IsEmpty(cut.FindAll("button"));
    }

    // Why: masking is about a screen somebody else can see. A list must not show its items before Reveal just
    // because it is drawn differently from text.
    [TestMethod]
    public void ASensitiveList_IsMaskedUntilRevealed()
    {
        // Given
        var cut = Render<OutputValue>(parameters => parameters
            .Add(value => value.Json, """["s3cr3t-one","s3cr3t-two"]""")
            .Add(value => value.Sensitive, true));

        // Then
        Assert.DoesNotContain("s3cr3t", cut.Markup);

        // When
        cut.Find("button").Click();

        // Then
        CollectionAssert.AreEqual(new[] { "s3cr3t-one", "s3cr3t-two" }, Values(cut));
    }

    // Why: a cluster's CA certificate is a string, not a collection. It keeps the cut that stops it pushing the rows
    // below it out of view.
    [TestMethod]
    public void ALongString_IsStillCut()
    {
        // When
        var cut = Render<OutputValue>(parameters => parameters
            .Add(value => value.Json, $"\"{new string('A', 1500)}\""));

        // Then
        Assert.IsEmpty(cut.FindAll(".output-collection"));
        Assert.AreEqual(221, cut.Find(".output-value").TextContent.Length);
        Assert.AreEqual("Show all 1500 characters", cut.Find("button").TextContent.Trim());
    }

    // Why: a service's address was text to copy into a browser by hand. A bare host stays text: how it is reached from
    // outside is not the page's to guess.
    [TestMethod]
    public void AWebAddress_IsALink_AndABareHostIsNot()
    {
        // When
        var address = Render<OutputValue>(parameters => parameters
            .Add(value => value.Json, "\"http://order-api.sandbox.northwind.dev.localhost:4480\""));
        var host = Render<OutputValue>(parameters => parameters
            .Add(value => value.Json, "\"order-api.sandbox.northwind.dev.localhost\""));
        var listed = Render<OutputValue>(parameters => parameters
            .Add(value => value.Json, """["https://console.example.com/x"]"""));

        // Then
        var link = address.Find("a");
        Assert.AreEqual("http://order-api.sandbox.northwind.dev.localhost:4480", link.GetAttribute("href"));
        Assert.AreEqual("_blank", link.GetAttribute("target"));
        Assert.IsEmpty(host.FindAll("a"));
        Assert.AreEqual("https://console.example.com/x", listed.Find(".output-entry-value a").GetAttribute("href"));
    }

    private static string[] Labels(IRenderedComponent<OutputValue> cut) =>
        [.. cut.FindAll("code.output-entry-label").Select(label => label.TextContent)];

    private static string[] Values(IRenderedComponent<OutputValue> cut) =>
        [.. cut.FindAll(".output-entry-value .schema-value-code").Select(value => value.TextContent)];
}
