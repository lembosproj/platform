using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Lembos.Core.Authorization;
using Lembos.IntegrationTests.Portal;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Lembos.IntegrationTests.Mcp;

/// <summary>
/// An AI tool from its first refused request to its last: it finds where to sign in, a person agrees in their browser,
/// it reads for them, and it stops when they withdraw (ADR006, ADR009).
/// </summary>
/// <remarks>
/// Written against the protocol and not with an MCP client library, so what is checked is what any tool is sent.
/// </remarks>
[TestClass]
public class AiToolTests
{
    private const string ClientId = "lembos-mcp";
    private const string Question = "Do you want to let an AI tool read Lembos for you?";

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    [TestCleanup]
    public async Task ForgetWhatWasAgreedAsync()
    {
        await SetAgreedAsync(ClientId, false);
        await SetAgreedAsync(BuiltInServiceAccounts.AgentRunner.ClientId, false);
    }

    // Why: each step here is another service's word taken on trust by the next. Every one is tested alone, and a tool
    // still cannot connect if two of them disagree about an address, a scope or an audience.
    [TestMethod]
    public async Task AToolSignsInAsAPerson_AndReadsForThem()
    {
        var page = await PortalBrowser.SignedOutAsync();

        try
        {
            var tokens = await ConnectAsync(page);

            // The tools this person may use, and none that changes anything.
            var offered = (await McpAsync(tokens.Access, "tools/list")).GetProperty("tools").EnumerateArray()
                .Select(tool => tool.GetProperty("name").GetString()).ToList();
            Assert.Contains("componentOverview", offered);
            Assert.Contains("documentationPageText", offered);
            Assert.DoesNotContain("createComponent", offered);
            Assert.DoesNotContain("applyInstance", offered);

            // A component, then its overview.
            var components = await ReadAsync(tokens.Access, "components", new { first = 1 });
            var component = components.GetProperty("rows")[0];
            var overview = await ReadAsync(
                tokens.Access, "componentOverview", new { id = component.GetProperty("id").GetString() });
            Assert.AreEqual(component.GetProperty("id").GetString(), overview.GetProperty("id").GetString());
            Assert.EndsWith($"/{component.GetProperty("name").GetString()}", overview.GetProperty("name").GetString());

            // No test reads a repository, so which pages there are is not known here; that the search runs is.
            var found = await ReadAsync(tokens.Access, "searchDocumentation", new { text = "deploy" });
            Assert.AreEqual(JsonValueKind.Array, found.GetProperty("rows").ValueKind);

            // The token is worth nothing at the API itself.
            using var direct = new HttpRequestMessage(HttpMethod.Post, "/graphql")
            {
                Content = JsonContent.Create(new { query = "{ me { id } }" })
            };
            direct.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.Access);
            using var refused = await LembosApp.OrchestratorClient.SendAsync(direct, TestContext.CancellationToken);
            Assert.AreEqual(HttpStatusCode.Unauthorized, refused.StatusCode);
        }
        finally
        {
            await page.Context.CloseAsync();
        }
    }

    // Why: a tool that lost its access with the browser's session would ask people to sign in every day. One that kept
    // it after they withdrew would make the withdrawal a word and nothing more.
    [TestMethod]
    public async Task AToolOutlivesTheBrowsersSignOut_AndStopsOnceThePersonWithdraws()
    {
        var page = await PortalBrowser.SignedOutAsync();

        try
        {
            var tokens = await ConnectAsync(page);

            // When they sign out of the browser
            await page.GotoAsync(PortalBrowser.Portal.ToString());
            await page.WaitForURLAsync(url => new Uri(url).Authority == PortalBrowser.Portal.Authority);
            var signOut = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Sign out" });
            await ClickUntilAsync(
                page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Account" }).First, signOut);
            await signOut.ClickAsync();
            await page.WaitForURLAsync(
                url => new Uri(url).Authority == LembosApp.PublicOrigin("identity").Authority,
                new PageWaitForURLOptions { Timeout = 30_000 });

            // Then the tool still reads
            tokens = await RefreshAsync(tokens.Refresh);
            Assert.IsNotEmpty((await McpAsync(tokens.Access, "tools/list")).GetProperty("tools").EnumerateArray());

            // When another tool asks, they are asked again, although they agreed to the first
            var (address, _) = Authorization("http://127.0.0.1:1/callback");
            await page.GotoAsync(address);
            await SignInAsync(page);
            await Expect(page.GetByText(Question)).ToBeVisibleAsync();

            // When they withdraw on their account page
            await page.GotoAsync(LembosApp.PublicOrigin("identity").ToString());
            var withdraw = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Withdraw", Exact = true });
            var confirm = page.GetByRole(AriaRole.Dialog)
                .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Withdraw", Exact = true });
            await ClickUntilAsync(withdraw, confirm);
            await confirm.ClickAsync();
            await Expect(page.GetByText("can no longer act on your behalf")).ToBeVisibleAsync();

            // Then the token it still holds stops reading, well before the five minutes it was issued for
            await ExpectRefusedAsync(tokens.Access, within: TimeSpan.FromSeconds(60));

            // And it cannot renew its access
            using var refused = await LembosApp.Client.PostAsync(
                "/connect/token", new FormUrlEncodedContent(Renewal(tokens.Refresh)), TestContext.CancellationToken);
            var reason = await refused.Content.ReadFromJsonAsync<JsonElement>(TestContext.CancellationToken);
            Assert.AreEqual("invalid_grant", reason.GetProperty("error").GetString());
        }
        finally
        {
            await page.Context.CloseAsync();
        }
    }

    // ── What an AI tool does to connect ──

    private async Task<(string Access, string Refresh)> ConnectAsync(IPage page)
    {
        // The refusal says where to learn how to sign in.
        using var refused = await SendAsync(null, "tools/list", null);
        Assert.AreEqual(HttpStatusCode.Unauthorized, refused.StatusCode);
        var challenge = refused.Headers.WwwAuthenticate.Single().Parameter!;
        var metadata = challenge.Split("resource_metadata=\"")[1].Split('"')[0];

        var resource = await LembosApp.McpClient.GetFromJsonAsync<JsonElement>(metadata, TestContext.CancellationToken);
        Assert.AreEqual(Resource, resource.GetProperty("resource").GetString());
        var issuer = resource.GetProperty("authorization_servers")[0].GetString()!.TrimEnd('/');

        // Codex connects only to a server that says it names itself in its answer (RFC 9207).
        var server = await LembosApp.Client.GetFromJsonAsync<JsonElement>(
            $"{issuer}/.well-known/oauth-authorization-server", TestContext.CancellationToken);
        Assert.IsTrue(server.GetProperty("authorization_response_iss_parameter_supported").GetBoolean());
        Assert.Contains("offline_access",
            server.GetProperty("scopes_supported").EnumerateArray().Select(scope => scope.GetString()));

        // The person agrees in their browser, which hands the tool a code on an address of its own.
        var port = LembosApp.FreeTcpPort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var redirect = $"http://127.0.0.1:{port}/callback";
        var (address, verifier) = Authorization(redirect);
        var returned = listener.GetContextAsync();

        await page.GotoAsync(address);
        await SignInAsync(page);
        await Expect(page.GetByText(Question)).ToBeVisibleAsync();
        await Expect(page.GetByText($"127.0.0.1:{port}")).ToBeVisibleAsync();

        // Not awaited yet: a click ends once the page it leads to has loaded, and that page is the answer given below.
        var agreed = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Yes", Exact = true }).ClickAsync();

        var callback = await returned.WaitAsync(TimeSpan.FromSeconds(30), TestContext.CancellationToken);
        var answer = HttpUtility.ParseQueryString(callback.Request.Url!.Query);
        callback.Response.Close("Connected."u8.ToArray(), willBlock: true);
        await agreed;

        Assert.IsNotNull(answer["code"], callback.Request.Url.Query);
        Assert.AreEqual(issuer, answer["iss"]?.TrimEnd('/'));

        return await TokensAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = answer["code"]!,
            ["code_verifier"] = verifier,
            ["redirect_uri"] = redirect,
            ["resource"] = Resource
        });
    }

    private static string Resource => new Uri(LembosApp.PublicOrigin("mcp"), "/mcp").ToString();

    private static (string Address, string Verifier) Authorization(string redirect)
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var asked = HttpUtility.ParseQueryString(string.Empty);
        asked["response_type"] = "code";
        asked["client_id"] = ClientId;
        asked["redirect_uri"] = redirect;
        asked["scope"] = "mcp offline_access";
        asked["state"] = Base64Url(RandomNumberGenerator.GetBytes(16));
        asked["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        asked["code_challenge_method"] = "S256";
        asked["resource"] = Resource;

        return ($"{LembosApp.PublicOrigin("identity")}connect/authorize?{asked}", verifier);
    }

    private static async Task SignInAsync(IPage page)
    {
        await page.GetByLabel("Email address").FillAsync(LembosApp.AdminEmail);
        await page.GetByLabel("Password").FillAsync(LembosApp.AdminPassword);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in", Exact = true }).ClickAsync();
    }

    /// <summary>Clicks until something shows: a page is drawn before it answers a click, and that click is lost.</summary>
    private static async Task ClickUntilAsync(ILocator button, ILocator shown)
    {
        for (var attempt = 1; ; attempt++)
        {
            await button.ClickAsync();

            try
            {
                await shown.WaitForAsync(new LocatorWaitForOptions { Timeout = 5_000 });
                return;
            }
            catch (TimeoutException) when (attempt < 5)
            {
            }
        }
    }

    private Task<(string Access, string Refresh)> RefreshAsync(string refreshToken) =>
        TokensAsync(Renewal(refreshToken));

    private static Dictionary<string, string> Renewal(string refreshToken) => new()
    {
        ["grant_type"] = "refresh_token",
        ["client_id"] = ClientId,
        ["refresh_token"] = refreshToken
    };

    private async Task<(string Access, string Refresh)> TokensAsync(Dictionary<string, string> asked)
    {
        using var response = await LembosApp.Client.PostAsync(
            "/connect/token", new FormUrlEncodedContent(asked), TestContext.CancellationToken);
        var answer = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.CancellationToken);

        // Never the whole answer: where it did work, it holds the tokens.
        Assert.IsTrue(response.IsSuccessStatusCode,
            answer.TryGetProperty("error_description", out var reason) ? reason.GetString() : response.StatusCode.ToString());

        return (answer.GetProperty("access_token").GetString()!, answer.GetProperty("refresh_token").GetString()!);
    }

    // ── What it then asks ──

    private async Task<JsonElement> ReadAsync(string token, string tool, object arguments)
    {
        var answer = await McpAsync(token, "tools/call", new { name = tool, arguments });
        var text = answer.GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.IsFalse(answer.TryGetProperty("isError", out var refused) && refused.GetBoolean(), $"{tool}: {text}");

        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task ExpectRefusedAsync(string token, TimeSpan within)
    {
        var until = DateTime.UtcNow + within;

        while (true)
        {
            using var response = await SendAsync(
                token, "tools/call", new { name = "components", arguments = new { first = 1 } });
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return;

            Assert.IsLessThan(until, DateTime.UtcNow, "The tool still reads after the person withdrew.");
            await Task.Delay(TimeSpan.FromSeconds(2), TestContext.CancellationToken);
        }
    }

    private async Task<JsonElement> McpAsync(string token, string method, object? parameters = null)
    {
        using var response = await SendAsync(token, method, parameters);
        var body = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);

        // An answer is one server-sent event.
        var message = body.Split('\n').Last(line => line.StartsWith("data:", StringComparison.Ordinal))["data:".Length..];
        var answer = JsonDocument.Parse(message).RootElement;
        Assert.IsTrue(answer.TryGetProperty("result", out var result), message);

        return result.Clone();
    }

    private Task<HttpResponseMessage> SendAsync(string? token, string method, object? parameters)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method, @params = parameters ?? new { } })
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2025-11-25");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return LembosApp.McpClient.SendAsync(request, TestContext.CancellationToken);
    }

    private Task SetAgreedAsync(string clientId, bool agreed) =>
        PlatformCalls.SetConsentAsync(GlobalAdminUser.Id, clientId, agreed, TestContext.CancellationToken);

    private static string Base64Url(byte[] bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);
}
