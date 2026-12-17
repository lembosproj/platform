using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Docs;
using DocumentationSearchPage = Lembos.Portal.Components.Workspace.Docs.Index;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The Workspace's documentation search: a match names the entity, the page and the heading, marks the words found,
/// and opens the entity's Docs tab at that heading (ADR021).
/// </summary>
[TestClass]
public class DocumentationSearchPageTests : PortalTestContext
{
    private static readonly Guid ComponentId = Guid.CreateVersion7();

    private IRenderedComponent<DocumentationSearchPage> Render(string? search, params object[] matches)
    {
        Holding(PermissionNames.CatalogComponentsRead);

        Answers[typeof(ISearchDocumentationResult)] = Stub.Of<ISearchDocumentationResult>(new
        {
            SearchDocumentation = Stub.For<ISearchDocumentationResult>("SearchDocumentation", new
            {
                TotalCount = matches.Length,
                Nodes = Stub.ListFor<ISearchDocumentation_SearchDocumentation>("Nodes", matches)
            })
        });

        if (search is not null)
            Navigation.NavigateTo($"/workspace/documentation?q={Uri.EscapeDataString(search)}");

        return Render<DocumentationSearchPage>();
    }

    // Why: with no words there is nothing to find, and an empty list there would read as documentation nobody wrote.
    [TestMethod]
    public void WithNoWords_ItAsksForThem_AndSearchesNothing()
    {
        var page = Render(null);

        page.WaitForAssertion(() => Assert.Contains("Search the documentation", page.Markup));
        Assert.IsFalse(Sent.OfType<string>().Any(), "a search was sent with no words");
    }

    [TestMethod]
    public void AMatch_OpensTheEntitysDocsTab_AtItsHeading_WithItsWordsMarked()
    {
        var page = Render("rotate", new
        {
            Id = Guid.CreateVersion7(),
            SubjectType = "component",
            SubjectId = ComponentId,
            SubjectName = "ordering/order-api",
            Path = "guides/run.md",
            PageTitle = "Running it",
            Heading = "Rotate the key",
            Anchor = "doc-rotate-the-key",
            Excerpt = "Run rotate-key before the release.",
            Marks = new[] { Stub.Of<ISearchDocumentation_SearchDocumentation_Nodes_Marks>(new { Start = 4, Length = 6 }) }
        });

        page.WaitForAssertion(() => Assert.Contains("ordering/order-api", page.Markup));

        var link = page.Find("a.documentation-match").GetAttribute("href");
        Assert.AreEqual(
            $"{EntityTypes.Components.HrefFor(ComponentId)}?tab=docs&doc=guides%2Frun.md#doc-rotate-the-key", link);
        Assert.AreEqual("rotate", page.Find("mark").TextContent);
        Assert.Contains("Rotate the key", page.Markup);
    }

    [TestMethod]
    public void AMarkOutsideTheExcerpt_IsLeftOut()
    {
        var parts = DocumentationMatches.Parts("short", [
            Stub.Of<ISearchDocumentation_SearchDocumentation_Nodes_Marks>(new { Start = 3, Length = 10 })
        ]).ToList();

        Assert.HasCount(1, parts);
        Assert.AreEqual(("short", false), parts[0]);
    }
}
