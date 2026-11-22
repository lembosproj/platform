using System.Reflection;
using Bunit;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// Every detail page, opened on an id that names nothing, says the link is stale.
/// </summary>
/// <remarks>
/// The cheapest test that renders a real page end to end. The orchestrator is <see cref="Inert"/>, so whatever
/// the page asks for comes back successful and empty — the not-found case — and the page has to get from its
/// route through its fetch to that state without throwing on the way.
/// <para>
/// Pages are found by their route rather than listed, so a new detail page is covered the day it is added, and
/// one that loses its route — the "renders on in-app navigation, 404s from a link" class — is noticed here.
/// </para>
/// </remarks>
[TestClass]
public class DetailPageNotFoundTests : PortalTestContext
{
    private static readonly Type[] DetailPages =
    [
        .. typeof(EntityTypes).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && IsDetailPage(type))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
    ];

    private static bool IsDetailPage(Type? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(EntityDetailPageBase<>))
                return true;
        }

        return false;
    }

    private static IEnumerable<object[]> Pages() => DetailPages.Select(page => new object[] { page.FullName! });

    private static Type Named(string name) => DetailPages.Single(page => page.FullName == name);

    // Why: a detail page is reached from a link, and a link carries the id. A page without a route taking one
    // renders when navigated to inside the app and nowhere else.
    [TestMethod]
    [DynamicData(nameof(Pages))]
    public void ADetailPage_IsRoutedByItsId(string name)
    {
        var routes = Named(name).GetCustomAttributes<RouteAttribute>().Select(route => route.Template).ToList();

        Assert.IsNotEmpty(routes, $"{name} has no @page route, so no link can open it.");
        Assert.IsTrue(routes.All(route => route.Contains("{Id:guid}", StringComparison.Ordinal)),
            $"{name} is routed as {string.Join(", ", routes)}, which carries no {{Id:guid}} for it to load.");
    }

    [TestMethod]
    [DynamicData(nameof(Pages))]
    public void ADetailPage_ForAnIdThatNamesNothing_RendersItsNotFoundState(string name)
    {
        var page = Named(name);
        var id = Guid.Parse("0198a0e4-0000-7000-8000-00000000dead");
        var route = page.GetCustomAttributes<RouteAttribute>().First().Template;

        Navigation.NavigateTo(route.Replace("{Id:guid}", id.ToString(), StringComparison.Ordinal));
        Render<MudBlazor.MudPopoverProvider>();

        var cut = Render(builder =>
        {
            builder.OpenComponent(0, page);
            builder.AddComponentParameter(1, nameof(EntityDetailPageBase<object>.Id), id);
            builder.CloseComponent();
        });

        cut.WaitForAssertion(() => Assert.Contains("No such ", cut.Markup, $"{name} never reached its not-found state."));
        Assert.IsEmpty(cut.FindAll("[role=status]"), $"{name} is still showing a spinner for an entity that does not exist.");
        Assert.IsEmpty(cut.FindAll(".mud-alert-outlined-error"), $"{name} rendered a failure for a request that succeeded.");
    }

    [TestMethod]
    public void EveryDetailPage_IsCovered()
    {
        // A floor rather than a count: it fails if discovery breaks and finds none, not when a page is added.
        Assert.IsGreaterThanOrEqualTo(17, DetailPages.Length);
    }
}
