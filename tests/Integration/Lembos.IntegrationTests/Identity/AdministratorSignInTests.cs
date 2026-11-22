using System.Net;
using System.Text.RegularExpressions;
using Npgsql;

namespace Lembos.IntegrationTests.Identity;

/// <summary>
/// That a person still signs in through the form, now that the form can hand a password on to a second factor.
/// </summary>
/// <remarks>
/// Driven over HTTP the way a browser does it — read the page for its form's hidden fields, post the form back,
/// follow the cookie — because the claim is about the deployed pair of pages and cookies: a password the sign-in
/// step accepts and then strands in the two-factor cookie would pass every unit test and leave the seeded
/// administrator, who is how a fresh installation is configured, unable to reach anything.
/// <para>
/// The fixture sets the administrator rule off; the paths it opens are Identity's own tests.
/// </para>
/// </remarks>
[TestClass]
public partial class AdministratorSignInTests
{
    public TestContext TestContext { get; set; } = null!;

    // Why: the one account a fresh installation is configured through. If the form stopped issuing it a session
    // — sending it to a code it has no authenticator for, say — nothing else in this suite would notice, since
    // every other person here signs in through the password grant.
    [TestMethod]
    public async Task TheSeededAdministratorSignsInThroughTheFormAndGetsASession()
    {
        var cookies = new CookieContainer();
        using var browser = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false });
        browser.BaseAddress = LembosApp.PublicOrigin("identity");

        var page = await browser.GetStringAsync("/account/login", TestContext.CancellationToken);

        var response = await browser.PostAsync("/account/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = Hidden(page, "_handler"),
            ["__RequestVerificationToken"] = Hidden(page, "__RequestVerificationToken"),
            ["Input.Email"] = LembosApp.AdminEmail,
            ["Input.Password"] = LembosApp.AdminPassword,
            ["Input.RememberMe"] = "false"
        }), TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode,
            await response.Content.ReadAsStringAsync(TestContext.CancellationToken));
        Assert.IsFalse(
            response.Headers.Location?.OriginalString.Contains("second-factor", StringComparison.Ordinal) ?? false,
            $"The administrator was sent to {response.Headers.Location} instead of being signed in.");

        var issued = cookies.GetCookies(browser.BaseAddress!).Select(cookie => cookie.Name).ToList();
        Assert.Contains(".Lembos.Identity.Application", issued, $"No session cookie was issued; the browser holds: {string.Join(", ", issued)}.");

        // And the session is one: the account page answers instead of sending the browser back to sign in.
        var account = await browser.GetAsync("/", TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, account.StatusCode, account.Headers.Location?.ToString());
    }

    // Why: the per-browser sign-out is only as good as what the authorization endpoint does with it. A browser whose
    // session has ended must get no new code for any application, however valid its cookie still looks — and the
    // tokens it was given must hang off an authorization that names the browser, or there is nothing to end.
    [TestMethod]
    public async Task ABrowserWhoseSessionEndedGetsNoNewCode()
    {
        // Given — the administrator signed in through the form
        var cookies = new CookieContainer();
        using var browser = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false });
        browser.BaseAddress = LembosApp.PublicOrigin("identity");

        var page = await browser.GetStringAsync("/account/login", TestContext.CancellationToken);
        var signedIn = await browser.PostAsync("/account/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = Hidden(page, "_handler"),
            ["__RequestVerificationToken"] = Hidden(page, "__RequestVerificationToken"),
            ["Input.Email"] = LembosApp.AdminEmail,
            ["Input.Password"] = LembosApp.AdminPassword,
            ["Input.RememberMe"] = "false"
        }), TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.Redirect, signedIn.StatusCode);

        // When — the Portal asks for a code
        var first = await browser.GetAsync(AuthorizeUrl(), TestContext.CancellationToken);

        // Then — a code, issued under an authorization tagged with this browser's session
        Assert.AreEqual(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Contains("code=", first.Headers.Location?.Query ?? "", $"No code was issued: {first.Headers.Location}");

        await using var connection = new NpgsqlConnection(LembosApp.IdentityConnectionString);
        await connection.OpenAsync(TestContext.CancellationToken);

        const string latestBrowserSession =
            """
            SELECT a."Properties"::jsonb ->> 'lembos_browser_session'
            FROM "OpenIddictAuthorizations" a JOIN "AspNetUsers" u ON a."Subject" = u."Id"::text
            WHERE u."Email" = @email AND a."Type" = 'ad-hoc'
            ORDER BY a."CreationDate" DESC LIMIT 1
            """;
        var session = await ScalarAsync(latestBrowserSession, null);
        Assert.IsNotNull(session, "The code was not issued under an authorization naming the browser.");

        // When — the browser is signed out from the account page, which ends its session
        await ScalarAsync("""UPDATE "BrowserSessions" SET "EndedAt" = now() WHERE "Id" = @session""", session);
        var second = await browser.GetAsync(AuthorizeUrl(), TestContext.CancellationToken);

        // Then — sent to sign in, not given a code
        Assert.AreEqual(HttpStatusCode.Redirect, second.StatusCode);
        Assert.Contains("/account/login", second.Headers.Location?.ToString() ?? "",
            $"An ended browser session was given {second.Headers.Location}.");

        async Task<string?> ScalarAsync(string sql, string? value)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            command.Parameters.AddWithValue("email", LembosApp.AdminEmail);
            command.Parameters.AddWithValue("session", value ?? "");
            return await command.ExecuteScalarAsync(TestContext.CancellationToken) as string;
        }
    }

    /// <summary>The Portal's authorization request, with a fixed PKCE challenge: the code is never redeemed here.</summary>
    private static string AuthorizeUrl() =>
        "/connect/authorize?client_id=portal&response_type=code&scope=openid&state=test"
        + $"&redirect_uri={Uri.EscapeDataString(new Uri(LembosApp.PublicOrigin("portal"), "/signin-oidc").ToString())}"
        + "&code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM&code_challenge_method=S256";

    private static string Hidden(string page, string name)
    {
        var match = HiddenInput().Matches(page).FirstOrDefault(input => input.Groups["name"].Value == name);
        Assert.IsNotNull(match, $"The sign-in page has no hidden '{name}' field.");
        return WebUtility.HtmlDecode(match.Groups["value"].Value);
    }

    [GeneratedRegex("""<input[^>]*type="hidden"[^>]*name="(?<name>[^"]+)"[^>]*value="(?<value>[^"]*)"[^>]*>""")]
    private static partial Regex HiddenInput();
}
