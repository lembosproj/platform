using Lembos.Portal.Components.Shared;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Lembos.IntegrationTests.Portal;

/// <summary>
/// Every kind the Portal has pages for: its list, and the detail page of the first row, against the sample.
/// </summary>
/// <remarks>
/// The kinds come from <see cref="EntityTypes"/>, so a kind added later is visited without a change here. Each is
/// opened in one of the four combinations of theme and width, in turn, so all four are covered without opening
/// every page four times; the test's name says which.
/// </remarks>
[TestClass]
public sealed class PortalPagesTests
{
    public TestContext TestContext { get; set; } = null!;

    private static readonly (string Name, ColorScheme Scheme, ViewportSize Size)[] Looks =
    [
        ("light, desktop", ColorScheme.Light, PortalBrowser.Desktop),
        ("dark, desktop", ColorScheme.Dark, PortalBrowser.Desktop),
        ("light, tablet", ColorScheme.Light, PortalBrowser.Tablet),
        ("dark, tablet", ColorScheme.Dark, PortalBrowser.Tablet)
    ];

    public static IEnumerable<object[]> Kinds() =>
        EntityTypes.All
            .Where(kind => kind is { Built: true, Browsable: true })
            .Select((kind, index) => new object[] { kind.Slug, Looks[index % Looks.Length].Name });

    [TestMethod]
    [DynamicData(nameof(Kinds))]
    public async Task ListAndDetailPagesRender(string slug, string look)
    {
        var kind = EntityTypes.BySlug(slug) ?? throw new AssertFailedException($"No kind {slug}.");
        var (_, scheme, size) = Looks.Single(candidate => candidate.Name == look);
        var failed = true;
        var portal = await PortalPage.SignedInAsync(scheme, size);

        try
        {
            // Given the list
            await portal.GoAsync(kind.Href);
            await Expect(portal.Page).ToHaveTitleAsync($"{kind.Label} · Lembos");
            await portal.ExpectSettledAsync($"The {kind.Label} list");
            Assert.AreEqual(scheme == ColorScheme.Dark, await portal.IsDarkAsync(), $"The {kind.Label} list's theme");
            await portal.ExpectAccessibleAsync($"The {kind.Label} list");

            // When its first row is opened
            var rows = portal.Page.Locator($".mud-main-content a[href*='{kind.Href}/']");
            if (await rows.CountAsync() == 0)
            {
                // Why: a list can have no row that opens a page — the audit log has no detail pages, and nothing is
                // deployed here to list as an instance. The list itself still had to render.
                failed = false;
                Assert.Inconclusive($"The {kind.Label} list has no row that opens a page of its own.");
            }

            await rows.First.ClickAsync();
            await portal.Page.WaitForURLAsync(url => url.Contains($"{kind.Href}/", StringComparison.Ordinal));

            // Then it loads that row, not the not-found page and not the title it shows before the row arrives
            await Expect(portal.Page).Not.ToHaveTitleAsync($"{kind.Singular} · Lembos",
                new PageAssertionsToHaveTitleOptions { Timeout = 30_000 });
            await Expect(portal.Page).Not.ToHaveTitleAsync(new System.Text.RegularExpressions.Regex("^Not found"));
            await portal.ExpectSettledAsync($"A {kind.Singular.ToLowerInvariant()}'s page");
            await portal.ExpectAccessibleAsync($"A {kind.Singular.ToLowerInvariant()}'s page");

            failed = false;
        }
        finally
        {
            await portal.CloseAsync(TestContext, failed);
        }
    }
}
