using Microsoft.Playwright;

namespace Lembos.IntegrationTests.Portal;

/// <summary>
/// One browser for the assembly, against the Portal <see cref="LembosApp"/> started, signed in once as the seeded
/// administrator.
/// </summary>
/// <remarks>
/// Signed in once and the session handed to each test as storage state: Identity limits interactive sign-ins, and a
/// sign-in per page would also test the sign-in more than the page. Chrome as installed, not a browser Playwright
/// downloads, because GitHub's runners and a developer's machine both have it; <c>LEMBOS_E2E_BROWSER_CHANNEL</c>
/// names another, and an empty value takes Playwright's own Chromium. <c>LEMBOS_E2E_HEADED</c> shows the window.
/// <para>
/// The browser accepts the development certificate without trusting it. Chrome on Linux reads its own certificate
/// store, not the directory CI trusts the certificate in for .NET, and every page failed there with
/// ERR_CERT_AUTHORITY_INVALID. That the certificate validates is the fixture's HTTP clients' to assert, not the
/// page tests'.
/// </para>
/// </remarks>
internal static class PortalBrowser
{
    public static readonly ViewportSize Desktop = new() { Width = 1440, Height = 900 };

    public static readonly ViewportSize Tablet = new() { Width = 768, Height = 1024 };

    private static readonly SemaphoreSlim Starting = new(1, 1);
    private static IPlaywright? _playwright;
    private static IBrowser? _browser;
    private static string? _signedIn;

    public static Uri Portal => LembosApp.PublicOrigin("portal");

    /// <summary>A page signed in as the administrator, in its own context.</summary>
    public static async Task<IPage> SignedInAsync(ColorScheme scheme, ViewportSize size)
    {
        var browser = await BrowserAsync();
        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            IgnoreHTTPSErrors = true,
            StorageState = _signedIn,
            ColorScheme = scheme,
            ViewportSize = size
        });

        return await context.NewPageAsync();
    }

    /// <summary>A page signed in as nobody, in its own context.</summary>
    public static async Task<IPage> SignedOutAsync(ColorScheme scheme = ColorScheme.Light)
    {
        var browser = await BrowserAsync();
        var context = await browser.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true, ViewportSize = Desktop, ColorScheme = scheme });
        return await context.NewPageAsync();
    }

    /// <summary>Signs the administrator in on Identity's form, from the Portal's own redirect to it.</summary>
    public static async Task SignInAsync(IPage page)
    {
        var identity = LembosApp.PublicOrigin("identity").Authority;

        await page.GotoAsync(Portal.ToString());
        await page.WaitForURLAsync(url => new Uri(url).Authority == identity);
        await page.GetByLabel("Email address").FillAsync(LembosApp.AdminEmail);
        await page.GetByLabel("Password").FillAsync(LembosApp.AdminPassword);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in", Exact = true }).ClickAsync();
        await page.WaitForURLAsync(url => new Uri(url).Authority == Portal.Authority,
            new PageWaitForURLOptions { Timeout = 60_000 });
    }

    public static async Task CloseAsync()
    {
        if (_browser is not null)
            await _browser.CloseAsync();

        _playwright?.Dispose();
    }

    private static async Task<IBrowser> BrowserAsync()
    {
        await Starting.WaitAsync();

        try
        {
            if (_browser is not null)
                return _browser;

            _playwright = await Playwright.CreateAsync();

            var channel = Environment.GetEnvironmentVariable("LEMBOS_E2E_BROWSER_CHANNEL") ?? "chrome";
            _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
            {
                Channel = channel.Length == 0 ? null : channel,
                Headless = Environment.GetEnvironmentVariable("LEMBOS_E2E_HEADED") is null
            });

            var context = await _browser.NewContextAsync(new BrowserNewContextOptions { IgnoreHTTPSErrors = true, ViewportSize = Desktop });
            var page = await context.NewPageAsync();
            await SignInAsync(page);
            _signedIn = await context.StorageStateAsync();
            await context.CloseAsync();

            return _browser;
        }
        finally
        {
            Starting.Release();
        }
    }
}
