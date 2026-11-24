using Bunit;
using Lembos.Core.Authorization;
using Lembos.Portal.Components.Layout;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The frame every list page is drawn in: which kind it shows, read from the address, and where a page's own parts
/// land in it.
/// </summary>
[TestClass]
public class ModuleLayoutTests : PortalTestContext
{
    public ModuleLayoutTests() => Holding(
        PermissionNames.CatalogComponentsRead, PermissionNames.CatalogApisRead,
        PermissionNames.CatalogDomainsRead, PermissionNames.CatalogSystemsRead);

    private IRenderedComponent<ModuleLayout> At(string path, RenderFragment body)
    {
        Navigation.NavigateTo(path);
        return Render<ModuleLayout>(parameters => parameters.Add(layout => layout.Body, body));
    }

    private static RenderFragment Rows(string text) => builder =>
    {
        builder.OpenElement(0, "p");
        builder.AddAttribute(1, "class", "rows");
        builder.AddContent(2, text);
        builder.CloseElement();
    };

    [TestMethod]
    public void AListsAddress_DrawsThatKindsFrame_WithThePageAsItsBody()
    {
        var cut = At(EntityTypes.Apis.Href, Rows("three APIs"));

        Assert.AreEqual(EntityTypes.Apis.Label, cut.Find("h1").TextContent);
        Assert.Contains(EntityTypes.Apis.Description, cut.Find(".browser-head").TextContent);
        Assert.AreEqual("three APIs", cut.Find(".browser-card-body .rows").TextContent);
    }

    // Why: the app's rail leads to a module's root, which forwards to its first list. Drawn outside the frame, that
    // forward threw the frame away and drew it again, which is the page load this layout exists to remove.
    [TestMethod]
    public void AModulesRoot_DrawsItsDefaultKindsFrame()
    {
        var cut = At("/workspace", Rows("forwarding"));

        var defaultKind = EntityTypes.DefaultFor(PortalModule.Workspace)!;
        Assert.Contains(defaultKind.Label, cut.Markup);
        Assert.HasCount(1, cut.FindAll(".browser-card-body .rows"));
    }

    // Why: a detail page under a list's address is not a list. Drawn in the list's frame it would sit inside a card
    // under a search box that searches nothing.
    [TestMethod]
    public void AnAddressThatIsNoList_DrawsOnlyTheBody()
    {
        var cut = At($"{EntityTypes.Apis.Href}/{Guid.NewGuid()}", Rows("an API"));

        Assert.IsEmpty(cut.FindAll(".browser"));
        Assert.AreEqual("an API", cut.Find(".rows").TextContent);
    }

    // Why: the page's count, filters and search are drawn by the frame, not where the page renders them. A part that
    // missed its place would vanish without an error.
    [TestMethod]
    public void APagesParts_LandInTheFrame()
    {
        var cut = At(EntityTypes.Apis.Href, Browser(activeFilters: 0));

        cut.WaitForAssertion(() => Assert.AreEqual("3 APIs", cut.Find(".browser-card-head .browser-count .count").TextContent));
        Assert.HasCount(1, cut.FindAll(".browser-card-head input"));
        Assert.AreEqual("New API", cut.Find(".browser-card-head .browser-actions .action").TextContent);
        Assert.AreEqual("three APIs", cut.Find(".browser-card-body .rows").TextContent);
    }

    // Why: the filters' sheet is a dialog like any other (ADR017), so it is an address: a link can open it, and the
    // back button closes it.
    [TestMethod]
    public void TheFunnel_OpensTheFiltersSheet_ThroughTheAddress()
    {
        var cut = At(EntityTypes.Apis.Href, Browser(activeFilters: 0));

        cut.WaitForAssertion(() => cut.Find(".browser-actions button[aria-label=Filters]").Click());

        cut.WaitForAssertion(() => Assert.AreEqual("dialog=filters", Query));
    }

    // Why: with the filters in a closed sheet, the funnel's badge is what says the rows are narrowed.
    [TestMethod]
    public void TheFunnel_CountsTheFiltersSet()
    {
        var cut = At(EntityTypes.Apis.Href, Browser(activeFilters: 2));

        cut.WaitForAssertion(() => Assert.AreEqual("2", cut.Find(".browser-actions .mud-badge").TextContent.Trim()));
    }

    private RenderFragment Browser(int activeFilters) => builder =>
    {
        builder.OpenComponent<ModuleBrowser>(0);
        builder.AddComponentParameter(1, nameof(ModuleBrowser.Type), EntityTypes.Apis);
        builder.AddComponentParameter(2, nameof(ModuleBrowser.SearchChanged),
            EventCallback.Factory.Create<string?>(this, _ => { }));
        builder.AddComponentParameter(3, nameof(ModuleBrowser.Count), Text("count", "3 APIs"));
        builder.AddComponentParameter(4, nameof(ModuleBrowser.Filters), Text("pill", "Owned by my groups"));
        builder.AddComponentParameter(5, nameof(ModuleBrowser.Actions), Text("action", "New API"));
        builder.AddComponentParameter(6, nameof(ModuleBrowser.ActiveFilterCount), activeFilters);
        builder.AddComponentParameter(7, nameof(ModuleBrowser.ChildContent), Rows("three APIs"));
        builder.CloseComponent();
    };

    private static RenderFragment Text(string cssClass, string text) => (RenderTreeBuilder builder) =>
    {
        builder.OpenElement(0, "span");
        builder.AddAttribute(1, "class", cssClass);
        builder.AddContent(2, text);
        builder.CloseElement();
    };
}
