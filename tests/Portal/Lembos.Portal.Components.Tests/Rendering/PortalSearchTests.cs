using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Docs;
using Lembos.Portal.Components.Shared.Search;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The Portal's search (ADR017, ADR021): everything the reader may read, grouped by kind, or one entity's
/// documentation; and a documentation match, which opens its page at the heading in each entity that shows it.
/// </summary>
[TestClass]
public class PortalSearchTests : PortalTestContext
{
    private static readonly Guid ComponentId = Guid.CreateVersion7();
    private static readonly Guid OtherId = Guid.CreateVersion7();

    private static IDocumentationMatchFields Match(string? excerpt = "Run rotate-key before the release.") =>
        Stub.Of<IDocumentationMatchFields>(new
        {
            Id = Guid.CreateVersion7(),
            Path = "guides/run.md",
            PageTitle = "Running it",
            Heading = "Rotate the key",
            Anchor = "doc-rotate-the-key",
            Excerpt = excerpt,
            Marks = excerpt is null
                ? Stub.ListFor<IDocumentationMatchFields>("Marks")
                : Stub.ListFor<IDocumentationMatchFields>("Marks", new { Start = 4, Length = 6 }),
            Subjects = Stub.ListFor<IDocumentationMatchFields>("Subjects",
                new { Type = "component", Id = ComponentId, Name = "ordering/order-api", Path = "guides/run.md" },
                new { Type = "component", Id = OtherId, Name = "ordering/payments-api", Path = "docs/guides/run.md" })
        });

    // Why: two entities can read one folder from different roots, so one page has a path in each. A link built from
    // the first entity's path opens "No such page" in the other's tab.
    [TestMethod]
    public void AMatch_NamesEachEntityThatShowsIt_WithALinkByItsOwnPath_ThatMarksTheWords()
    {
        var view = Render<DocumentationMatchView>(parameters => parameters
            .Add(match => match.Match, Match())
            .Add(match => match.Href, "/somewhere")
            .Add(match => match.ShowSubjects, true)
            .Add(match => match.Searched, "rotate"));

        Assert.AreEqual("rotate", view.Find("mark").TextContent);

        var links = view.FindAll(".documentation-match-subject a").Select(link => link.GetAttribute("href")).ToList();
        Assert.HasCount(2, links);
        Assert.AreEqual(
            $"{EntityTypes.Components.HrefFor(OtherId)}?tab=docs&doc=docs%2Fguides%2Frun.md&mark=rotate#doc-rotate-the-key",
            links.Single(link => link!.Contains(OtherId.ToString())));
    }

    // Why: the database keeps no page text, so a page the store lost comes back with no line. It must still be listed.
    [TestMethod]
    public void AMatchWithNoLine_IsStillListed()
    {
        var view = Render<DocumentationMatchView>(parameters => parameters
            .Add(match => match.Match, Match(excerpt: null))
            .Add(match => match.Href, "/somewhere"));

        Assert.AreEqual("/somewhere", view.Find("a.documentation-match-link").GetAttribute("href"));
        Assert.IsEmpty(view.FindAll(".documentation-match-excerpt"));
    }

    private async Task<IRenderedComponent<MudDialogProvider>> OpenAsync(SearchScope? scope = null)
    {
        Render<MudPopoverProvider>();
        var dialogs = Render<MudDialogProvider>();
        var service = Services.GetRequiredService<IDialogService>();

        await dialogs.InvokeAsync(() => service.ShowAsync<PortalSearchDialog>(
            "Search", new DialogParameters<PortalSearchDialog> { { search => search.Scope, scope } }));

        dialogs.WaitForAssertion(() => Assert.IsNotEmpty(dialogs.FindAll("input")));
        return dialogs;
    }

    private static object Found() => Stub.Of<ISearchPortalResult>(new
    {
        SearchDocumentation = Stub.For<ISearchPortalResult>("SearchDocumentation", new
        {
            TotalCount = 1,
            Nodes = Stub.ListFor<ISearchPortal_SearchDocumentation>("Nodes", new
            {
                Id = Guid.CreateVersion7(),
                Path = "README.md",
                PageTitle = "Checkout",
                Subjects = Stub.ListFor<IDocumentationMatchFields>("Subjects",
                    new { Type = "component", Id = ComponentId, Name = "ordering/order-api", Path = "README.md" })
            })
        }),
        Components = Stub.For<ISearchPortalResult>("Components", new
        {
            TotalCount = 1,
            Nodes = Stub.ListFor<ISearchPortal_Components>("Nodes", new { Id = ComponentId, Name = "ordering/order-api" })
        })
    });

    // Why: a kind the reader may not read is refused by the server; offered as a chip, or asked for, it fails the
    // search or leads nowhere.
    [TestMethod]
    public async Task TheSearch_OffersOnlyTheKindsTheReaderMayRead_AndGroupsWhatItFindsByKind()
    {
        Holding(PermissionNames.CatalogComponentsRead);
        Answers[typeof(ISearchPortalResult)] = Found();
        var dialogs = await OpenAsync();

        var chips = dialogs.FindAll(".portal-search-kinds .mud-chip").Select(chip => chip.TextContent.Trim()).ToList();
        CollectionAssert.AreEqual(new[] { "All", "Documentation", "Components" }, chips);

        dialogs.Find("input").Input("checkout");

        dialogs.WaitForAssertion(() =>
        {
            var groups = dialogs.FindAll(".portal-search-group-head").Select(head => head.TextContent).ToList();
            Assert.HasCount(2, groups);
            StringAssert.Contains(groups[0], "Documentation");
            StringAssert.Contains(groups[1], "Components");
        }, TimeSpan.FromSeconds(2));

        Assert.AreEqual(EntityTypes.Components.HrefFor(ComponentId), dialogs.Find("a.portal-search-hit").GetAttribute("href"));
        Assert.Contains("checkout", Sent.OfType<string>().ToList());
    }

    // Why: opened from a Docs tab, the search is of that entity's documentation, and the reader can widen it without
    // typing again.
    [TestMethod]
    public async Task OpenedFromADocsTab_ItSearchesThatDocumentation_AndCanBeWidened()
    {
        Holding(PermissionNames.CatalogComponentsRead);
        var dialogs = await OpenAsync(new SearchScope(ComponentId, "component"));

        var chips = dialogs.FindAll(".portal-search-kinds .mud-chip").Select(chip => chip.TextContent.Trim()).ToList();
        CollectionAssert.AreEqual(new[] { "This component's documentation", "Everywhere" }, chips);
        Assert.AreEqual("Search this component's documentation", dialogs.Find("input").GetAttribute("placeholder"));
    }
}
