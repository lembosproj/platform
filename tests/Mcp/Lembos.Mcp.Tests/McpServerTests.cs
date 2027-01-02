using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Lembos.Core.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Lembos.Mcp.Tests;

/// <summary>The server as an AI tool meets it: signing in, what it offers, and what it reads.</summary>
[TestClass]
public class McpServerTests
{
    private const string Origin = "https://mcp.lembos.test";

    private StandInPlatform _platform = null!;
    private WebApplicationFactory<Program> _server = null!;

    [TestInitialize]
    public async Task StartAsync()
    {
        _platform = await StandInPlatform.StartAsync(TestContext.CancellationToken);

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportPkcs8PrivateKeyPem();

        _server = new WebApplicationFactory<Program>().WithWebHostBuilder(host => host
            .UseEnvironment("Development")
            .UseSetting("Mcp:Url", Origin)
            .UseSetting("Identity:Url", _platform.Url)
            .UseSetting("Identity:AgentRunnerPrivateKey", pem)
            .UseSetting("PlatformServices:Orchestrator", _platform.Url));
    }

    [TestCleanup]
    public async Task StopAsync()
    {
        await _server.DisposeAsync();
        await _platform.DisposeAsync();
    }

    // ── Signing in ──

    // Why: this is all an AI tool has to go on. It reads the address in the challenge, and from there learns where to
    // send the person and what to ask for.
    [TestMethod]
    public async Task WithoutAToken_TheToolLearnsWhereToSignIn()
    {
        using var refused = await SendAsync(token: null);
        var challenge = refused.Headers.WwwAuthenticate.ToString();

        Assert.AreEqual(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains($"resource_metadata=\"{Origin}/.well-known/oauth-protected-resource/mcp\"", challenge);
        Assert.Contains("scope=\"mcp\"", challenge);

        var metadata = await Client().GetFromJsonAsync<JsonElement>(
            "/.well-known/oauth-protected-resource/mcp", TestContext.CancellationToken);

        Assert.AreEqual($"{Origin}/mcp", metadata.GetProperty("resource").GetString());
        Assert.AreEqual(_platform.Url, metadata.GetProperty("authorization_servers")[0].GetString());
        Assert.AreEqual("mcp", metadata.GetProperty("scopes_supported")[0].GetString());
    }

    // Why: a token for the API must be worth nothing here, as one for this server is worth nothing at the API. Otherwise
    // whoever is given one can use it at the other.
    [TestMethod]
    public async Task ATokenForAnotherService_IsRefused()
    {
        using var refused = await SendAsync(_platform.PersonsToken(audience: "lembos-orchestrator"));

        Assert.AreEqual(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.IsEmpty(_platform.Exchanges);
    }

    [TestMethod]
    public async Task ATokenOfAnotherIssuer_IsRefused()
    {
        using var refused = await SendAsync(_platform.PersonsToken(issuer: "https://elsewhere.test/"));

        Assert.AreEqual(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    // Why: a person who withdrew their agreement is asked again only if their tool sends them to sign in, which it does
    // for a 401 and for nothing else.
    [TestMethod]
    public async Task APersonWhoDidNotAgree_IsSentToSignIn()
    {
        using var refused = await SendAsync(_platform.PersonsToken(agreed: false));

        Assert.AreEqual(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Contains("resource_metadata", refused.Headers.WwwAuthenticate.ToString());
        Assert.IsEmpty(_platform.Exchanges);
    }

    // Why: failed exchanges spend a budget that everybody's agents share. A tool that keeps trying with a token
    // Identity refused would stop everybody else's.
    [TestMethod]
    public async Task ATokenIdentityRefused_IsNotSentAgain()
    {
        _platform.ExchangeStatus = 400;
        var token = _platform.PersonsToken();

        using var first = await SendAsync(token);
        using var second = await SendAsync(token);

        Assert.AreEqual(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, second.StatusCode);
        Assert.HasCount(1, _platform.Exchanges);
    }

    // Why: an Identity that is briefly away must not sign everybody out, and must be asked again when it is back.
    [TestMethod]
    public async Task WhenIdentityDoesNotAnswer_TheToolIsToldToTryAgain()
    {
        _platform.ExchangeStatus = 500;
        var token = _platform.PersonsToken();

        using var refused = await SendAsync(token);
        _platform.ExchangeStatus = 200;
        using var answered = await SendAsync(token);

        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.IsNotNull(refused.Headers.RetryAfter);
        Assert.AreEqual(HttpStatusCode.OK, answered.StatusCode);
    }

    // Why: the specification asks for it. A page on another site could otherwise call a server its visitor can reach.
    [TestMethod]
    [DataRow("https://elsewhere.test", HttpStatusCode.Forbidden)]
    [DataRow("null", HttpStatusCode.Forbidden)]
    [DataRow(Origin, HttpStatusCode.OK)]
    public async Task ARequestFromAnotherSitesPage_IsRefused(string origin, HttpStatusCode expected)
    {
        using var answer = await SendAsync(_platform.PersonsToken(), origin);

        Assert.AreEqual(expected, answer.StatusCode);
    }

    // ── Reading ──

    [TestMethod]
    public async Task APersonIsOfferedTheirTools_AndEachSaysItOnlyReads()
    {
        await using var client = await ConnectAsync();

        var tools = await client.ListToolsAsync(cancellationToken: TestContext.CancellationToken);
        var names = tools.Select(tool => tool.Name).ToList();

        Assert.Contains("componentOverview", names);
        Assert.DoesNotContain("policies", names, "The person may not read policies.");
        Assert.DoesNotContain("registerComponent", names);
        Assert.IsTrue(tools.All(tool => tool.ProtocolTool.Annotations?.ReadOnlyHint is true));
        Assert.Contains("componentOverview", client.ServerInstructions!);
    }

    // Why: the list is one person's. Without these, a gateway between tools and this server may keep it for everybody.
    [TestMethod]
    public async Task TheListOfTools_IsKeptForThisPersonAlone_AndNotForLong()
    {
        await using var client = await ConnectAsync();

        var list = await client.ListToolsAsync(new ListToolsRequestParams(), TestContext.CancellationToken);

        Assert.AreEqual(CacheScope.Private, list.CacheScope);
        Assert.AreEqual(TimeSpan.FromMinutes(1), list.TimeToLive);
    }

    // Why: the person's own token must never leave this server. What reaches the API names the AI Agent Runner, which
    // is how the audit log and the limits tell an agent from its person.
    [TestMethod]
    public async Task AComponentIsReadWithTheRunnersToken_ExchangedOnce()
    {
        await using var client = await ConnectAsync();

        var answer = await CallAsync(client, "componentOverview", new() { ["id"] = Guid.NewGuid() });
        await CallAsync(client, "componentOverview", new() { ["id"] = Guid.NewGuid() });

        Assert.AreNotEqual(true, answer.IsError);
        Assert.AreEqual("""{"id":"1","name":"payments"}""", TextOf(answer));
        Assert.IsTrue(_platform.ApiTokens.All(token => token == $"Bearer {_platform.DelegatedToken}"));
        Assert.AreEqual(BuiltInServiceAccounts.AgentRunner.ClientId, Assert.ContainsSingle(_platform.Exchanges)["client_id"]);
    }

    [TestMethod]
    public async Task ASpentLimit_IsAnAnswerTheAgentCanRead()
    {
        _platform.ApiStatus = 429;
        _platform.ApiAnswer = """{"errors":[{"message":"Try again in 20 seconds.","extensions":{"code":"RATE_LIMITED","retryAfter":20}}]}""";
        await using var client = await ConnectAsync();

        var answer = await CallAsync(client, "componentOverview", new() { ["id"] = Guid.NewGuid() });

        Assert.IsTrue(answer.IsError);
        Assert.Contains("\"retryAfter\":20", TextOf(answer));
        Assert.HasCount(1, _platform.Queries, "The call was sent again, which spends the limit it ran into.");
    }

    // Why: the API refuses an address that keeps sending refused tokens, and every person's tool calls it from this
    // server's. One person who signed out everywhere would stop everybody's.
    [TestMethod]
    public async Task ATokenTheApiRefuses_IsNotUsedAgain()
    {
        await using var client = await ConnectAsync();
        await CallAsync(client, "componentOverview", new() { ["id"] = Guid.NewGuid() });
        _platform.ApiStatus = 401;
        _platform.ApiAnswer = "";
        _platform.ExchangeStatus = 400;

        var refused = await CallAsync(client, "componentOverview", new() { ["id"] = Guid.NewGuid() });
        await Assert.ThrowsAsync<Exception>(
            () => CallAsync(client, "componentOverview", new() { ["id"] = Guid.NewGuid() }));

        Assert.IsTrue(refused.IsError);
        Assert.HasCount(2, _platform.Queries);
        Assert.HasCount(2, _platform.Exchanges);
    }

    // Why: a tool sends several calls at once, and a refused exchange spends a budget everybody shares.
    [TestMethod]
    public async Task CallsThatArriveTogether_MakeOneExchange()
    {
        var token = _platform.PersonsToken();

        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => SendAsync(token)));

        Assert.IsTrue(answers.All(answer => answer.IsSuccessStatusCode));
        Assert.HasCount(1, _platform.Exchanges);
    }

    [TestMethod]
    public async Task AnApiThatIsAway_IsAnAnswerToo()
    {
        _platform.ApiStatus = 502;
        _platform.ApiAnswer = "Bad gateway";
        await using var client = await ConnectAsync();

        var answer = await CallAsync(client, "componentOverview", new() { ["id"] = Guid.NewGuid() });

        Assert.IsTrue(answer.IsError);
        Assert.Contains("UNAVAILABLE", TextOf(answer));
    }

    // Why: the list is only what is shown. An agent can send any name, so the call asks the same question again.
    [TestMethod]
    [DataRow("policies")]
    [DataRow("registerComponent")]
    public async Task AToolThatIsNotOffered_CannotBeCalled(string name)
    {
        await using var client = await ConnectAsync();

        await Assert.ThrowsAsync<McpException>(() => CallAsync(client, name, []));

        Assert.IsEmpty(_platform.Queries);
    }

    public TestContext TestContext { get; set; } = null!;

    private HttpClient Client() => _server.CreateClient(new() { BaseAddress = new Uri(Origin) });

    private async Task<McpClient> ConnectAsync()
    {
        var http = Client();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _platform.PersonsToken());

        return await McpClient.CreateAsync(
            new HttpClientTransport(
                new() { Endpoint = new Uri($"{Origin}/mcp"), TransportMode = HttpTransportMode.StreamableHttp }, http),
            cancellationToken: TestContext.CancellationToken);
    }

    private async Task<CallToolResult> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments) =>
        await client.CallToolAsync(tool, arguments, cancellationToken: TestContext.CancellationToken);

    private static string TextOf(CallToolResult answer) => ((TextContentBlock)answer.Content.Single()).Text;

    private Task<HttpResponseMessage> SendAsync(string? token, string? origin = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "initialize",
                @params = new
                {
                    protocolVersion = "2025-11-25",
                    capabilities = new { },
                    clientInfo = new { name = "test", version = "1" }
                }
            })
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (origin is not null)
            request.Headers.Add("Origin", origin);

        return Client().SendAsync(request, TestContext.CancellationToken);
    }
}
