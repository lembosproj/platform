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
        Assert.Contains("catalog:apis:read", cut.Find("dt#apis + dd .api-field-actions").TextContent);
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

    // Why: a tool given the wrong client id or address fails on its own sign-in page, where nothing points back here.
    [TestMethod]
    public void EveryAiTool_IsGivenTheServersAddressAndTheClientId()
    {
        foreach (var settings in AiToolSettings.For("https://mcp.test/mcp"))
        {
            Assert.Contains("https://mcp.test/mcp", settings.Text, settings.Tool);
            Assert.Contains(AiToolSettings.ClientId, settings.Text, settings.Tool);
        }
    }

    [TestMethod]
    public void TheSettingsForAnAiTool_AreShown()
    {
        Navigation.NavigateTo("/reference/api");

        var cut = Render<ApiReference>();

        Assert.Contains("claude mcp add --transport http --client-id lembos-mcp lembos https://mcp.test/mcp",
            cut.Find(".api-start-ai pre").TextContent);
        Assert.EndsWith("/brands/claude-code.svg", cut.Find(".api-start-tool [aria-selected] img").GetAttribute("src")!);

        cut.FindAll(".api-start-tool [role=tab]").Single(tab => tab.GetAttribute("aria-label") == "Codex").Click();

        Assert.AreEqual("Codex", cut.Find(".api-start-settings h4").TextContent);
        Assert.StartsWith("codex mcp add", cut.Find(".api-start-ai pre").TextContent);
    }

    // Why: a type's name alone says nothing of where it sits in a reference of eight hundred; the module it is grouped
    // under does.
    [TestMethod]
    public void AType_IsShownUnderItsModule_InTheTrail()
    {
        Navigation.NavigateTo("/reference/api?type=ApiSpecVersion");

        Render<ApiReference>();

        var trail = Services.GetRequiredService<BreadcrumbService>().Items.Select(item => item.Text).ToList();
        CollectionAssert.AreEqual(new[] { "Platform API", "Catalog", "ApiSpecVersion" }, trail);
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
    // playground that refuses what it was opened for, so a mutation is offered as a command to run instead.
    [TestMethod]
    public void TryIt_IsOfferedUnderQueries_AndCopyAsCurlUnderMutations()
    {
        Navigation.NavigateTo("/reference/api?type=Query");
        var queries = Render<ApiReference>();
        var tryIt = queries.Find("dt#apis + dd .api-try");
        Assert.AreEqual(ApiReference.PlaygroundHref("apis"), tryIt.GetAttribute("href"));
        Assert.IsEmpty(queries.FindAll(".api-copy-curl"));

        Navigation.NavigateTo("/reference/api?type=Mutation");
        var mutations = Render<ApiReference>();
        Assert.IsEmpty(mutations.FindAll(".api-try"));
        Assert.IsNotEmpty(mutations.FindAll("dt#archiveApi + dd .api-copy-curl"));
    }
}

/// <summary>The same page where the installation runs no MCP server.</summary>
[TestClass]
public class ApiReferenceWithoutMcpTests : PortalTestContext
{
    protected override string? McpUrl => null;

    // Why: an installation may run no MCP server. Offering its settings would send people to an address that is not there.
    [TestMethod]
    public void WithoutAnMcpServer_ThePageSaysNothingOfAiTools()
    {
        Navigation.NavigateTo("/reference/api");

        var cut = Render<ApiReference>();

        Assert.IsEmpty(cut.FindAll(".api-start-ai"));
    }
}
