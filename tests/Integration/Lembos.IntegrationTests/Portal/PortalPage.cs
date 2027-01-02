using System.Globalization;
using System.Text.RegularExpressions;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Lembos.IntegrationTests.Portal;

/// <summary>A Portal page under test, with the script errors it threw.</summary>
internal sealed partial class PortalPage
{
    private readonly List<string> _errors = [];

    private PortalPage(IPage page)
    {
        Page = page;
        page.PageError += (_, error) => _errors.Add(error);
    }

    public IPage Page { get; }

    /// <summary>The sheet open on the page: every dialog in the Portal opens as one.</summary>
    public ILocator Sheet => Page.GetByRole(AriaRole.Dialog);

    public static async Task<PortalPage> SignedInAsync(ColorScheme scheme, ViewportSize size) =>
        new(await PortalBrowser.SignedInAsync(scheme, size));

    public static async Task<PortalPage> SignedOutAsync(ColorScheme scheme = ColorScheme.Light) =>
        new(await PortalBrowser.SignedOutAsync(scheme));

    /// <summary>Opens a Portal path, such as <c>/workspace/apis?dialog=new</c>.</summary>
    public async Task GoAsync(string path)
    {
        await Page.GotoAsync(new Uri(PortalBrowser.Portal, path).ToString());
        await Expect(Page).ToHaveURLAsync(new Regex($"^{Regex.Escape(PortalBrowser.Portal.ToString().TrimEnd('/'))}/"));
    }

    /// <summary>
    /// Waits for every request the page made to come back, then checks that none failed and no script threw.
    /// </summary>
    /// <remarks>
    /// A request in flight is a status region (RequestState, and the pages that wait for more than one), so its absence
    /// is the signal; the Portal holds its connection open, so the network never goes idle. A failed request is the
    /// outlined error alert RequestState draws with the server's message, which the failure text then carries.
    /// </remarks>
    public async Task ExpectSettledAsync(string what)
    {
        // Divs only: MudBlazor's badge, the notification count on the bell, is a live status region too, and it
        // stays once the platform has sent something.
        var busy = Page.Locator("div[role=status][aria-live=polite]");
        var until = DateTime.UtcNow.AddSeconds(30);

        while (await busy.CountAsync() > 0)
        {
            if (DateTime.UtcNow > until)
            {
                var regions = await busy.EvaluateAllAsync<string[]>("all => all.map(e => e.outerHTML.slice(0, 300))");
                Assert.Fail($"{what} was still loading after 30 seconds: {string.Join(" | ", regions)}");
            }

            await Page.WaitForTimeoutAsync(250);
        }

        var failed = Page.Locator(".mud-alert-outlined-error");
        if (await failed.CountAsync() > 0)
            Assert.Fail($"{what} showed an error: {await failed.First.InnerTextAsync()}");

        Assert.IsEmpty(_errors, $"{what} threw: {string.Join(" | ", _errors)}");
    }

    /// <summary>
    /// Checks the page as it stands against WCAG 2.1 A and AA with axe, failing on every violation with the elements it
    /// is about.
    /// </summary>
    /// <remarks>
    /// What axe can decide: names, roles, contrast, nesting. Whether focus moves sensibly through a sheet, or a page
    /// reads in a sensible order, is left to the tests that drive it and to review.
    /// </remarks>
    public async Task ExpectAccessibleAsync(string what)
    {
        // Measured with every fade off: halfway through one, the colours are blends that no reader is left looking at.
        // Waiting for the fades is not enough, because a page drawn by the server is drawn again, and fades in again,
        // once it is connected.
        await Page.EvaluateAsync(
            """
            () => {
                const still = new CSSStyleSheet();
                still.replaceSync('*, *::before, *::after { animation: none !important; transition: none !important; }');
                document.adoptedStyleSheets = [...document.adoptedStyleSheets, still];
            }
            """);

        var result = await Page.RunAxe(Wcag21AA);
        if (result.Violations.Length == 0)
            return;

        var found = result.Violations.Select(violation =>
            $"{violation.Id} ({violation.Impact}): {violation.Help}, at " +
            string.Join("; ", violation.Nodes.Take(3).Select(node =>
                $"{string.Join(" ", node.Target)} — {node.Any?.FirstOrDefault()?.Message ?? node.Html}")));

        Assert.Fail($"{what} breaks WCAG 2.1 AA:\n{string.Join("\n", found)}");
    }

    private static readonly AxeRunOptions Wcag21AA = new()
    {
        RunOnly = new RunOnlyOptions { Type = "tag", Values = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"] }
    };

    /// <summary>Waits until the page is drawn in <paramref name="scheme"/>, and fails where it never is.</summary>
    /// <remarks>
    /// The first render cannot know the browser's theme, so a first visit is drawn light and turns dark once the browser
    /// has answered. A list can have loaded before that.
    /// </remarks>
    public async Task ExpectThemeAsync(ColorScheme scheme, string what)
    {
        var dark = scheme == ColorScheme.Dark;
        var until = DateTime.UtcNow.AddSeconds(10);

        while (await IsDarkAsync() != dark)
        {
            if (DateTime.UtcNow > until)
                Assert.Fail($"{what} was still not drawn {(dark ? "dark" : "light")} after 10 seconds.");

            await Page.WaitForTimeoutAsync(100);
        }
    }

    /// <summary>Whether the page is drawn dark: its background's luminance, so it holds whatever the palette is.</summary>
    private async Task<bool> IsDarkAsync()
    {
        var background = await Page.EvaluateAsync<string>("getComputedStyle(document.body).backgroundColor");
        var channels = Channels().Matches(background).Select(match => double.Parse(match.Value, CultureInfo.InvariantCulture)).ToArray();
        return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2] < 128;
    }

    /// <summary>
    /// Closes the page, keeping a screenshot of it when the test failed, among the results CI uploads.
    /// </summary>
    public async Task CloseAsync(TestContext test, bool failed)
    {
        if (failed && !Page.IsClosed)
        {
            var file = Path.Combine(test.TestResultsDirectory ?? Path.GetTempPath(), $"{test.TestDisplayName ?? test.TestName}.png"
                .Replace('"', '\'').Replace(':', '-').Replace('/', '-'));
            await Page.ScreenshotAsync(new PageScreenshotOptions { Path = file, FullPage = true });
            test.AddResultFile(file);
        }

        await Page.Context.CloseAsync();
    }

    [GeneratedRegex(@"\d+(\.\d+)?")]
    private static partial Regex Channels();
}
