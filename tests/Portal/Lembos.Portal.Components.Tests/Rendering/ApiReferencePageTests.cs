using Bunit;
using Lembos.Components.Services;
using Lembos.Portal.Components.Reference;
using Lembos.Portal.Components.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The API reference as a reader uses it: a type opened from the address, and a search that narrows the list.</summary>
[TestClass]
public class ApiReferencePageTests : PortalTestContext
{
    // Why: a link to the reference names one type; opening it on another, or on nothing, makes the link worthless.
    [TestMethod]
    public void TheTypeInTheAddress_IsOpen_WithItsFieldsTypesLinked_AndItsPermissions()
    {
        // Given
        Navigation.NavigateTo("/reference/api?type=Query");

        // When
        var cut = Render<ApiReference>();

        // Then
        Assert.AreEqual("Queries", cut.Find(".api-type-head h2").TextContent);
        var apis = cut.Find("dt#apis");
        Assert.IsTrue(apis.QuerySelectorAll("a").Any(link => link.GetAttribute("href")!.Contains("type=ApiConnection")));
        Assert.Contains("catalog:apis:read", apis.TextContent);
        Assert.AreEqual("page", cut.Find(".api-type-link.selected").GetAttribute("aria-current"));
    }

    // Why: the reference opened from the menu names no type. An empty pane there reads as a page that failed to load,
    // and every client starts from the queries anyway.
    [TestMethod]
    [DataRow("/reference/api?tab=reference")]
    [DataRow("/reference/api?type=NoSuchTypeAnyMore")]
    public void WithNoTypeItKnowsInTheAddress_TheQueriesAreOpen(string address)
    {
        // Given
        Navigation.NavigateTo(address);

        // When
        var cut = Render<ApiReference>();

        // Then
        Assert.AreEqual("Queries", cut.Find(".api-type-head h2").TextContent);
        Assert.AreEqual("Queries", cut.Find(".api-type-link.selected").TextContent.Trim());
    }

    // Why: the page opened from the menu is where a reader new to the API starts. Opening on the reference, they meet
    // eight hundred types before learning where the API is or how to get a token.
    [TestMethod]
    public void OpenedWithoutATab_ThePageStartsWithHowToReachTheApi()
    {
        // Given
        Navigation.NavigateTo("/reference/api");

        // When
        var cut = Render<ApiReference>();

        // Then
        Assert.Contains("https://orchestrator.test/graphql", cut.Find(".api-start").TextContent);
        Assert.IsTrue(cut.FindAll(".api-start a").Any(link => link.GetAttribute("href") == PlatformApiAddress.SignInAsYourselfDocs));
        Assert.AreEqual("Getting started", Services.GetRequiredService<BreadcrumbService>().Items.Last().Text);
    }

    // Why: a search that matches nothing must say so, rather than leave a blank list that reads as a broken page.
    [TestMethod]
    public void ASearchThatMatchesNothing_SaysSo()
    {
        // Given
        Navigation.NavigateTo("/reference/api?q=no-such-thing-anywhere");

        // When
        var cut = Render<ApiReference>();

        // Then
        Assert.IsEmpty(cut.FindAll(".api-type-link"));
        Assert.Contains("no-such-thing-anywhere", cut.Find(".api-types").TextContent);
    }

    // Why: "Try it" beside a query links to the playground tab started from that query. A blank playground would
    // leave the person to write by hand what the button promised.
    [TestMethod]
    public void ThePlayground_StartsFromTheQueryInTheAddress_AndTheTrailLeadsBackToTheReference()
    {
        // Given
        Navigation.NavigateTo(ApiReference.PlaygroundHref("apis"));

        // When
        var cut = Render<ApiReference>();

        // Then
        Assert.IsTrue(cut.FindComponents<DocumentEditor>().Any(editor => editor.Instance.Value?.Contains("apis(first: 5)") == true));
        var trail = Services.GetRequiredService<BreadcrumbService>().Items;
        Assert.AreEqual(ApiReference.Path, trail[0].Href);
        Assert.AreEqual("Playground", trail[^1].Text);
    }

    // Why: the button is what makes the playground reachable from a query. Shown on a mutation it would open a
    // playground that refuses what it was opened for.
    [TestMethod]
    public void TryIt_IsOfferedBesideQueries_AndNotBesideMutations()
    {
        Navigation.NavigateTo("/reference/api?type=Query");
        var tryIt = Render<ApiReference>().Find("dt#apis .api-try");
        Assert.AreEqual(ApiReference.PlaygroundHref("apis"), tryIt.GetAttribute("href"));

        Navigation.NavigateTo("/reference/api?type=Mutation");
        Assert.IsEmpty(Render<ApiReference>().FindAll(".api-try"));
    }
}
