using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Lembos.IntegrationTests.Portal;

/// <summary>The Identity Server's own pages, checked as the Portal's are: a person meets them first.</summary>
[TestClass]
public sealed class IdentityPagesTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    [DataRow("light")]
    [DataRow("dark")]
    public async Task TheSignInAndAccountPagesAreAccessible(string theme)
    {
        var scheme = theme == "dark" ? ColorScheme.Dark : ColorScheme.Light;
        var identity = LembosApp.PublicOrigin("identity");
        var failed = true;
        var signedOut = await PortalPage.SignedOutAsync(scheme);
        var signedIn = await PortalPage.SignedInAsync(scheme, PortalBrowser.Desktop);

        try
        {
            // Given the pages a person meets before signing in
            await signedOut.Page.GotoAsync(new Uri(identity, "/account/login").ToString());
            await Expect(signedOut.Page.GetByLabel("Email address")).ToBeVisibleAsync();
            await signedOut.ExpectAccessibleAsync("Identity's sign-in page");

            await signedOut.Page.GotoAsync(new Uri(identity, "/account/forgot-password").ToString());
            await Expect(signedOut.Page.GetByRole(AriaRole.Heading).First).ToBeVisibleAsync();
            await signedOut.ExpectAccessibleAsync("Identity's forgotten password page");

            // And the account page, once signed in
            await signedIn.Page.GotoAsync(identity.ToString());
            await Expect(signedIn.Page.GetByRole(AriaRole.Heading).First).ToBeVisibleAsync();
            await signedIn.Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            await signedIn.ExpectAccessibleAsync("Identity's account page");

            failed = false;
        }
        finally
        {
            await signedOut.CloseAsync(TestContext, failed);
            await signedIn.CloseAsync(TestContext, failed);
        }
    }
}
