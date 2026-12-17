using System.Reflection;
using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Docs;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// An entity's Docs tab: the pages beside the one open, the commit they were read at, and a failed read said above the
/// documentation read before.
/// </summary>
[TestClass]
public class DocumentationTabTests : PortalTestContext
{
    private static readonly Guid ComponentId = Guid.CreateVersion7();

    private static readonly object Source = new
    {
        Repository = "https://github.com/acme/checkout",
        Ref = "main",
        Folder = "docs",
        FolderUrl = "https://github.com/acme/checkout/tree/main/docs"
    };

    private IRenderedComponent<DocumentationTab> Render(object? documentation, object? page = null, params string[] permissions)
    {
        Holding([PermissionNames.CatalogComponentsRead, .. permissions]);

        Answers[typeof(IGetComponentDocumentationResult)] = Stub.Of<IGetComponentDocumentationResult>(new
        {
            Component = Stub.For<IGetComponentDocumentationResult>("Component", new
            {
                Id = ComponentId,
                Documentation = documentation is null
                    ? null
                    : Stub.For<IGetComponentDocumentation_Component>("Documentation", documentation),
                DocumentationPage = page is null
                    ? null
                    : Stub.For<IGetComponentDocumentation_Component>("DocumentationPage", page)
            })
        });

        return Render<DocumentationTab>(parameters => parameters
            .Add(tab => tab.Of, DocumentedEntity.Component)
            .Add(tab => tab.SubjectId, ComponentId));
    }

    private static object Documentation(object? snapshot = null, object? failure = null, bool reading = false) => new
    {
        Id = Guid.CreateVersion7(),
        Reading = reading,
        Source = Nested(typeof(IDocumentationFields), "Source", Source),
        Snapshot = snapshot,
        LastFailure = failure
    };

    private static object Snapshot(params (string Path, string Title)[] pages)
    {
        var type = Declared(typeof(IDocumentationFields), "Snapshot");
        var element = Declared(type, "Pages").GetGenericArguments()[0];
        var list = Array.CreateInstance(element, pages.Length);

        for (var index = 0; index < pages.Length; index++)
            list.SetValue(Of(element, new { pages[index].Path, pages[index].Title }), index);

        return Of(type, new
        {
            Commit = "0123456789abcdef0123456789abcdef01234567",
            ReadAt = DateTimeOffset.UtcNow.AddHours(-2),
            Source = Nested(type, "Source", Source),
            Pages = list
        });
    }

    private static object Page(string path, string html) => new
    {
        Path = path,
        Title = "Checkout",
        Html = html,
        Headings = Stub.ListFor<IDocumentationPageFields>("Headings",
            new { Level = 1, Anchor = "checkout", Text = "Checkout" },
            new { Level = 2, Anchor = "run-it", Text = "Run it" })
    };

    [TestMethod]
    public void NoSource_IsAnEmptyState_OfferingToAddOne_ToThoseWhoMayChangeTheComponent()
    {
        var tab = Render(null, null, PermissionNames.CatalogComponentsWrite);

        tab.WaitForAssertion(() =>
        {
            Assert.Contains("No documentation", tab.Markup);
            Assert.Contains("Add documentation", tab.Markup);
        });
    }

    // Why: an action that the server would refuse is hidden, never offered (ADR017).
    [TestMethod]
    public void AReader_IsOfferedNoChange()
    {
        var tab = Render(Documentation(Snapshot(("README.md", "Checkout"))), Page("README.md", "<h1 id=\"checkout\">Checkout</h1>"));

        tab.WaitForAssertion(() => Assert.Contains("Checkout", tab.Markup));
        Assert.DoesNotContain("Read the documentation again", tab.Markup);
        Assert.DoesNotContain("Add documentation", tab.Markup);
    }

    [TestMethod]
    public void ASnapshot_ListsItsPages_BesideTheOneOpen_WithTheCommitItWasReadAt()
    {
        var tab = Render(
            Documentation(Snapshot(("README.md", "Checkout"), ("guides/run.md", "Running it"))),
            Page("README.md", "<h1 id=\"checkout\">Checkout</h1><p>Takes <strong>payments</strong>.</p>"),
            PermissionNames.CatalogComponentsWrite);

        tab.WaitForAssertion(() =>
        {
            Assert.Contains("Running it", tab.Markup);
            Assert.Contains("<strong>payments</strong>", tab.Markup);
            Assert.Contains("0123456789ab", tab.Markup);
            Assert.Contains("https://github.com/acme/checkout/tree/main/docs", tab.Markup);
            Assert.Contains("doc=README.md#run-it\"", tab.Markup);
            Assert.Contains("Read the documentation again", tab.Markup);
        });

        var open = tab.Find("a.open");
        Assert.AreEqual("Checkout", open.TextContent);
    }

    // Why: a link between pages is an address on this page; one that dropped the tab would open the Overview.
    [TestMethod]
    public void EachPage_IsALinkToThisTab_WithThePageOpen()
    {
        Navigation.NavigateTo($"/workspace/components/{ComponentId}?tab=docs&doc=guides%2Frun.md");

        var tab = Render(Documentation(Snapshot(("README.md", "Checkout"), ("guides/run.md", "Running it"))),
            Page("guides/run.md", "<h1>Running it</h1>"));

        tab.WaitForAssertion(() => Assert.AreEqual("Running it", tab.Find("a.open").TextContent));

        var link = tab.FindAll(".documentation-pages a").Single(anchor => anchor.TextContent == "Checkout");
        var href = link.GetAttribute("href")!;
        Assert.Contains("tab=docs", href);
        Assert.Contains("doc=README.md", href);
    }

    // Why: a folder of fifty pages listed flat repeats its folder in every title and buries the page a reader looks for.
    [TestMethod]
    public void Pages_AreGroupedByFolder_WithTheFoldersNameLeftOff_AndOnlyTheOpenPagesFolderOpen()
    {
        Navigation.NavigateTo($"/workspace/components/{ComponentId}?tab=docs&doc=automation%2Fbehaviors.md");

        var tab = Render(
            Documentation(Snapshot(
                ("README.md", "Domain Model"),
                ("automation/README.md", "Automation — Domain Model"),
                ("automation/behaviors.md", "Automation — Behaviors"),
                ("catalog/README.md", "Catalog — Domain Model"))),
            Page("automation/behaviors.md", "<h1>Automation — Behaviors</h1>"));

        tab.WaitForAssertion(() => Assert.HasCount(2, tab.FindAll("nav.documentation-pages .documentation-folder")));

        var folders = tab.FindAll("nav.documentation-pages .documentation-folder details");
        Assert.AreEqual("Automation", folders[0].QuerySelector("summary")!.TextContent);
        Assert.IsTrue(folders[0].HasAttribute("open"), "the open page's folder is closed");
        Assert.IsFalse(folders[1].HasAttribute("open"), "a folder without the open page is open");
        Assert.AreEqual("Behaviors", tab.Find("nav.documentation-pages a.open").TextContent);

        // A phone shows the same pages behind one line naming the page open, closed.
        var compact = tab.Find("details.documentation-pages-compact");
        Assert.IsFalse(compact.HasAttribute("open"));
        Assert.Contains("Checkout", compact.QuerySelector("summary")!.TextContent);
    }

    [TestMethod]
    [DataRow("Automation — Behaviors", "automation", "Behaviors")]
    [DataRow("Behaviors", "automation", "Behaviors")]
    [DataRow("ADR018: Source Access", "architecture-decisions", "ADR018: Source Access")]
    public void ATitle_LeavesOffTheFolderItIsListedUnder(string title, string folder, string label) =>
        Assert.AreEqual(label, DocumentationTree.Shorten(title, DocumentationTree.Humanize(folder)));

    // Why: a failed read keeps the documentation read before; a reader must not take it for the newest.
    [TestMethod]
    public void AFailedRead_IsSaidAboveTheDocumentationReadBefore()
    {
        var failure = Nested(typeof(IDocumentationFields), "LastFailure", new
        {
            Message = "'main' is not a tag, branch or commit.",
            FailedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            Source = Nested(Declared(typeof(IDocumentationFields), "LastFailure"), "Source", Source)
        });

        var tab = Render(Documentation(Snapshot(("README.md", "Checkout")), failure), Page("README.md", "<h1>Checkout</h1>"));

        tab.WaitForAssertion(() =>
        {
            Assert.Contains("The last read failed", tab.Markup);
            Assert.Contains("is not a tag, branch or commit", tab.Markup);
            Assert.Contains("What is shown was read", tab.Markup);
        });
    }

    [TestMethod]
    public void AReadAskedForBeforeAnySnapshot_SaysThePagesAreComing()
    {
        var tab = Render(Documentation(reading: true));

        tab.WaitForAssertion(() => Assert.Contains("Its pages appear here once it is read.", tab.Markup));
    }

    // ── Stubs of selections nested in fragments, whose generated names are not stable ──

    private static object Nested(Type owner, string property, object values) => Of(Declared(owner, property), values);

    private static Type Declared(Type owner, string property) =>
        owner.GetProperty(property, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)?.PropertyType
        ?? owner.GetInterfaces().Select(parent => parent.GetProperty(property)?.PropertyType).FirstOrDefault(type => type is not null)
        ?? throw new ArgumentException($"{owner.Name} has no property '{property}'.");

    private static object Of(Type type, object values) =>
        typeof(Stub).GetMethod(nameof(Stub.Of))!.MakeGenericMethod(type).Invoke(null, [values])!;
}
