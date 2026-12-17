using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Lembos.IntegrationTests.Portal;

/// <summary>Signing in and out through the browser, and the Platform API page, which runs queries as the person.</summary>
[TestClass]
public sealed partial class PortalSignInTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task APersonSignsInAndOut()
    {
        var failed = true;
        var portal = await PortalPage.SignedOutAsync();

        try
        {
            // Given a person signed in through Identity's form
            await PortalBrowser.SignInAsync(portal.Page);
            await Expect(portal.Page).ToHaveTitleAsync("Lembos");
            await portal.ExpectSettledAsync("Home");
            await portal.ExpectAccessibleAsync("Home");

            // When they sign out from the account menu
            await portal.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Account" }).First.ClickAsync();
            await portal.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Sign out" }).ClickAsync();

            // Then the Portal asks for a sign-in again
            await portal.Page.WaitForURLAsync(url => new Uri(url).Authority == LembosApp.PublicOrigin("identity").Authority,
                new PageWaitForURLOptions { Timeout = 30_000 });
            await portal.Page.GotoAsync(PortalBrowser.Portal.ToString());
            await Expect(portal.Page.GetByLabel("Email address")).ToBeVisibleAsync();

            failed = false;
        }
        finally
        {
            await portal.CloseAsync(TestContext, failed);
        }
    }

    // Both themes: the editors draw their own colours, which the Portal's theme does not reach.
    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    public async Task ThePlatformApiPageBrowsesTheSchemaAndRunsAQuery(string theme)
    {
        var failed = true;
        var portal = await PortalPage.SignedInAsync(theme == "dark" ? ColorScheme.Dark : ColorScheme.Light, PortalBrowser.Desktop);

        try
        {
            // Given the reference, which reads the schema
            await portal.GoAsync("/reference/api?tab=reference");
            await portal.ExpectSettledAsync("The API reference");
            await portal.ExpectAccessibleAsync("The API reference");
            await Expect(portal.Page.GetByRole(AriaRole.Navigation, new PageGetByRoleOptions { Name = "Types" })
                .GetByRole(AriaRole.Link).First).ToBeVisibleAsync();

            // When the playground runs the query it opens with
            await portal.GoAsync("/reference/api?tab=playground");
            await Expect(portal.Page.Locator(".cm-editor").First).ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
            await portal.Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Run", Exact = true }).ClickAsync();

            // Then the API answers it as the person, and the editors loaded without an error
            await Expect(portal.Page.Locator(".mud-chip").Filter(new LocatorFilterOptions { HasTextRegex = Success() }))
                .ToBeVisibleAsync(new LocatorAssertionsToBeVisibleOptions { Timeout = 30_000 });
            await portal.ExpectSettledAsync("The playground");
            await portal.ExpectAccessibleAsync("The playground");

            failed = false;
        }
        finally
        {
            await portal.CloseAsync(TestContext, failed);
        }
    }

    [GeneratedRegex(@"^\s*2\d\d\s*$")]
    private static partial Regex Success();
}
