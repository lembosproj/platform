using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HotChocolate.Language;
using Lembos.Core.Authorization;
using Lembos.Core.Configuration;
using Lembos.Core.Http;
using Lembos.Orchestrator.Application;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.GraphQL;
using Lembos.Orchestrator.GraphQL.Execution;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// What each caller may ask of the API in a window, and what it is told when it has asked for too much.
/// </summary>
[TestClass]
public class RateLimitTests
{
    private static readonly Guid Person = Guid.CreateVersion7();

    /// <summary>A client outside the platform: the CLI, a pipeline, somebody's integration.</summary>
    private const string ThirdParty = "reporting-job";

    private static RateLimitWindow Window(int permits) => new() { PermitLimit = permits, Window = TimeSpan.FromHours(1) };

    private static RateLimitConfig Config(int queryCost = 10_000, int mutations = 3, int agentQueryCost = 6_000) => new()
    {
        QueryCost = Window(queryCost),
        AgentQueryCost = Window(agentQueryCost),
        Mutations = Window(mutations)
    };

    private static PrincipalRateLimits Limits(RateLimitConfig? config = null) =>
        new(config ?? Config(), NullLogger<PrincipalRateLimits>.Instance);

    // ── Each window ──

    // Why: the reason the windows exist. A script with somebody's token looping over list queries spent nothing
    // anybody counted, and the database was the bottleneck for everybody until it stopped.
    [TestMethod]
    public void AQueryWithinTheWindowIsAdmitted_AndTheOneThatOverrunsItIsRefused()
    {
        using var limits = Limits();

        limits.Admit(Person, ThirdParty, OperationType.Query, 5_000);
        limits.Admit(Person, ThirdParty, OperationType.Query, 5_000);
        var refused = Assert.ThrowsExactly<RateLimitedException>(() => limits.Admit(Person, ThirdParty, OperationType.Query, 1));

        Assert.IsNotNull(refused.RetryAfter, "A spent window should say when it has room again.");
        Assert.Contains("reads", refused.Message);
        Assert.Contains("Try again in", refused.Message);
    }

    // Why: a change is a command with its own transaction and audit entry, which a cost estimate does not price.
    [TestMethod]
    public void MutationsAreCountedAndTheOneOverTheWindowIsRefused()
    {
        using var limits = Limits();

        for (var change = 0; change < 3; change++)
            limits.Admit(Person, ThirdParty, OperationType.Mutation, 1);

        var refused = Assert.ThrowsExactly<RateLimitedException>(() => limits.Admit(Person, ThirdParty, OperationType.Mutation, 1));

        Assert.Contains("changes", refused.Message);
    }

    // Why: the platform doing its job is not a caller to slow down. The Portal acting for the person at the keyboard,
    // its watcher following every page on every pod, the Worker running every team's work — a window sized for a
    // script would be an outage the platform caused itself the first busy hour.
    [TestMethod]
    [DataRow("portal-person")]
    [DataRow("portal-watcher")]
    [DataRow("execution-agent")]
    public void ThePlatformsOwnCallersAreNotLimited(string caller)
    {
        using var limits = Limits();
        var (principal, client) = caller switch
        {
            "portal-person" => (Person, RateLimitConfig.PortalClientId),
            "portal-watcher" => (BuiltInServiceAccounts.PortalWatcher.Id, BuiltInServiceAccounts.PortalWatcher.ClientId),
            _ => (BuiltInServiceAccounts.ExecutionAgent.Id, BuiltInServiceAccounts.ExecutionAgent.ClientId)
        };

        for (var open = 0; open < 50; open++)
        {
            limits.Admit(principal, client, OperationType.Subscription, 1);
            limits.Admit(principal, client, OperationType.Mutation, 1);
            limits.Admit(principal, client, OperationType.Query, OperationCost.Maximum);
        }
    }

    // Why: an operator who has sized an integration — a reporting job, a one-off import — needs a way to let it run
    // hot that is not raising every third party's window to match it.
    [TestMethod]
    public void AnExceptedClientIsNotLimited_AndOthersStillAre()
    {
        var config = Config();
        config.ExemptClients.Add(ThirdParty);
        using var limits = Limits(config);

        for (var change = 0; change < 10; change++)
            limits.Admit(Person, ThirdParty, OperationType.Mutation, 1);

        for (var change = 0; change < 3; change++)
            limits.Admit(Person, "cli", OperationType.Mutation, 1);

        Assert.ThrowsExactly<RateLimitedException>(() => limits.Admit(Person, "cli", OperationType.Mutation, 1));
    }

    // Why: what the Portal spends as somebody must not be what their script runs out of, or the other way round —
    // the window is for the script, and only the script spends it.
    [TestMethod]
    public void WhatAPersonDoesThroughThePortalSpendsNothingOfTheirWindow()
    {
        using var limits = Limits();

        for (var change = 0; change < 10; change++)
            limits.Admit(Person, RateLimitConfig.PortalClientId, OperationType.Mutation, 1);

        for (var change = 0; change < 3; change++)
            limits.Admit(Person, ThirdParty, OperationType.Mutation, 1);
    }

    // Why: an agent reads in a loop nobody watches. Sharing its person's window, it would use up what their scripts need,
    // and with none it could take the database from everybody (ADR009).
    [TestMethod]
    public void AnAgentActingForAPerson_SpendsWindowsOfItsOwn()
    {
        using var limits = Limits();
        var agent = BuiltInServiceAccounts.AgentRunner.ClientId;

        limits.Admit(Person, agent, OperationType.Query, 6_000);
        Assert.ThrowsExactly<RateLimitedException>(() => limits.Admit(Person, agent, OperationType.Query, 1));
        limits.Admit(Person, ThirdParty, OperationType.Query, 10_000);

        for (var change = 0; change < 3; change++)
            limits.Admit(Person, agent, OperationType.Mutation, 1);

        Assert.ThrowsExactly<RateLimitedException>(() => limits.Admit(Person, agent, OperationType.Mutation, 1));
        limits.Admit(Person, ThirdParty, OperationType.Mutation, 1);
        limits.Admit(Guid.CreateVersion7(), agent, OperationType.Query, 6_000);
    }

    // Why: a token that names no client cannot be shown to be the platform's, so it is limited like any other.
    [TestMethod]
    public void ATokenNamingNoClientIsLimited()
    {
        using var limits = Limits();

        for (var change = 0; change < 3; change++)
            limits.Admit(Person, null, OperationType.Mutation, 1);

        Assert.ThrowsExactly<RateLimitedException>(() => limits.Admit(Person, null, OperationType.Mutation, 1));
    }

    // Why: a principal's window is its own. One person's script running out must not refuse their colleagues.
    [TestMethod]
    public void EachPrincipalSpendsOnlyItsOwnWindow()
    {
        using var limits = Limits();
        var colleague = Guid.CreateVersion7();

        for (var change = 0; change < 3; change++)
            limits.Admit(Person, ThirdParty, OperationType.Mutation, 1);

        Assert.ThrowsExactly<RateLimitedException>(() => limits.Admit(Person, ThirdParty, OperationType.Mutation, 1));
        limits.Admit(colleague, ThirdParty, OperationType.Mutation, 1);
    }

    // Why: a document aliasing more changes than a whole window holds is never admitted, so "try again in a
    // minute" would send the caller round the same refusal for ever.
    [TestMethod]
    public void AMutationLargerThanAWholeWindowIsRefusedWithoutAWait()
    {
        using var limits = Limits();

        var refused = Assert.ThrowsExactly<RateLimitedException>(() => limits.Admit(Person, ThirdParty, OperationType.Mutation, 4));

        Assert.IsNull(refused.RetryAfter);
        Assert.Contains("at most 3 changes", refused.Message);
    }

    // ── Configuration ──

    // Why: the Portal's tokens are the platform's only by the client they name, and that name is written in three
    // places — Identity's registry, the Portal's settings and this API's exemption. Renamed in one, every person in the
    // Portal would become a third party, and the Portal would refuse its own pages the first busy minute with nothing
    // failing to start.
    [TestMethod]
    public void ThePortalsClientIsTheOneThisApiExempts()
    {
        var portal = Settings("src/Portal/Lembos.Portal.WebApp/appsettings.json");
        var identity = Settings("src/Identity/Lembos.Identity.Server/appsettings.json");

        Assert.AreEqual(RateLimitConfig.PortalClientId, portal.GetProperty("Identity").GetProperty("ClientId").GetString());
        Assert.IsTrue(
            identity.GetProperty("OpenIdConnect").GetProperty("Applications").TryGetProperty(RateLimitConfig.PortalClientId, out _),
            "Identity registers no client under the id this API exempts as the Portal.");
    }

    // Why: a query is admitted only when its whole cost fits, so a query window below the most a query may cost
    // refuses the Portal's most expensive screen for ever, and nothing says why.
    [TestMethod]
    public void AQueryWindowSmallerThanTheMostAQueryMayCostIsRefusedAtStartup()
    {
        var failures = Config(queryCost: OperationCost.Maximum - 1, agentQueryCost: OperationCost.Maximum - 1).Validate().ToList();

        Assert.Contains(failure => failure.Contains("RateLimit:QueryCost:PermitLimit"), failures);
        Assert.Contains(failure => failure.Contains("RateLimit:AgentQueryCost:PermitLimit"), failures);
    }

    // Why: the defaults are what every installation runs on; they have to pass their own rules.
    [TestMethod]
    public void TheDefaultsAreValid() => Assert.IsEmpty(new RateLimitConfig().Validate().ToList());

    // ── What the caller is told ──

    // Why: a bare 429 is a status a GraphQL client cannot read. The refusal is an error with its own code, saying
    // when to retry — and the status and header are for whatever sits in front of the client.
    [TestMethod]
    [DataRow("application/graphql-response+json", HttpStatusCode.TooManyRequests)]
    [DataRow("text/event-stream", HttpStatusCode.TooManyRequests)]
    // A client asking for plain JSON stops at any status but 200 before it reads the body.
    [DataRow("application/json", HttpStatusCode.OK)]
    public async Task ARefusalIsAnErrorWithItsOwnCode_AndSaysWhenToRetry(string accept, HttpStatusCode status)
    {
        await using var api = await Api.StartAsync(Config(queryCost: OperationCost.MinimumCharge), ThirdParty, TestContext.CancellationToken);

        using var admitted = await api.QueryAsync("{ __typename }", accept, TestContext.CancellationToken);
        using var refused = await api.QueryAsync("{ __typename }", accept, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, admitted.StatusCode);
        Assert.AreEqual(status, refused.StatusCode);
        Assert.IsNotNull(refused.Headers.RetryAfter);

        var error = ErrorIn(await refused.Content.ReadAsStringAsync(TestContext.CancellationToken));
        var extensions = error.GetProperty("extensions");

        Assert.AreEqual(OrchestratorErrorFilter.RateLimited, extensions.GetProperty("code").GetString());
        Assert.IsGreaterThan(0, extensions.GetProperty(OrchestratorErrorFilter.RetryAfterExtension).GetInt32());
        Assert.Contains("Try again in", error.GetProperty("message").GetString()!);
    }

    // Why: a query whose fields are priced at nothing still costs the database a round trip; charged nothing, the
    // cheapest list could be looped without the window ever noticing.
    [TestMethod]
    public async Task AQueryPricedAtNothingIsStillCharged()
    {
        await using var api = await Api.StartAsync(Config(queryCost: OperationCost.MinimumCharge * 2), ThirdParty, TestContext.CancellationToken);
        const string json = "application/graphql-response+json";

        using var first = await api.QueryAsync("{ __typename }", json, TestContext.CancellationToken);
        using var second = await api.QueryAsync("{ __typename }", json, TestContext.CancellationToken);
        using var third = await api.QueryAsync("{ __typename }", json, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, second.StatusCode);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, third.StatusCode);
    }

    // Why: whether a caller is the Portal is read off the token the request carries. This is the path a real request
    // takes to that answer, where the cases above hand it over.
    [TestMethod]
    public async Task ARequestThroughThePortalsClientIsNotCharged()
    {
        await using var api = await Api.StartAsync(Config(queryCost: OperationCost.MinimumCharge), RateLimitConfig.PortalClientId, TestContext.CancellationToken);
        const string json = "application/graphql-response+json";

        for (var read = 0; read < 3; read++)
        {
            using var response = await api.QueryAsync("{ __typename }", json, TestContext.CancellationToken);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, $"Read {read}.");
        }
    }

    // Why: the console sends what a person typed through the Portal's own token. Left exempt like the Portal's pages,
    // it would let anybody signed in run unlimited queries from a browser tab.
    [TestMethod]
    public async Task AQueryFromThePortalsConsoleIsChargedToThePerson()
    {
        await using var api = await Api.StartAsync(Config(queryCost: OperationCost.MinimumCharge), RateLimitConfig.PortalClientId, TestContext.CancellationToken);
        const string json = "application/graphql-response+json";

        using var first = await api.QueryAsync("{ __typename }", json, TestContext.CancellationToken, fromConsole: true);
        using var second = await api.QueryAsync("{ __typename }", json, TestContext.CancellationToken, fromConsole: true);

        Assert.AreEqual(HttpStatusCode.OK, first.StatusCode);
        Assert.AreEqual(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    // ── Unauthenticated, per address ──

    // Why: only a refusal for want of a principal spends. Counting a fault would leave every Portal pod — one
    // address for everybody on it — refused for a window after Identity came back from an outage.
    [TestMethod]
    [DataRow(StatusCodes.Status200OK)]
    [DataRow(StatusCodes.Status500InternalServerError)]
    public async Task OnlyARequestRefusedForWantOfAPrincipalIsCounted(int outcome)
    {
        using var limiter = Unauthenticated(permits: 2);

        for (var request = 0; request < 5; request++)
            Assert.AreEqual(outcome, await SendAsync(limiter, outcome));
    }

    // Why: the reason for refusing before authentication. Each invented token is introspected at Identity, so an
    // address that has spent its window is turned away before its next one is sent anywhere.
    [TestMethod]
    public async Task AnAddressThatHasSpentItsWindowIsRefusedWithoutBeingAuthenticated()
    {
        using var limiter = Unauthenticated(permits: 2);
        var reached = 0;

        Assert.AreEqual(StatusCodes.Status401Unauthorized, await SendAsync(limiter, StatusCodes.Status401Unauthorized, () => reached++));
        Assert.AreEqual(StatusCodes.Status401Unauthorized, await SendAsync(limiter, StatusCodes.Status401Unauthorized, () => reached++));
        Assert.AreEqual(StatusCodes.Status429TooManyRequests, await SendAsync(limiter, StatusCodes.Status401Unauthorized, () => reached++));

        Assert.AreEqual(2, reached, "The refused request reached the pipeline behind the limiter.");
    }

    // Why: the same, against the host as composed — that the limiter is in the pipeline at all, and ahead of the
    // gate that answers 401 — at the default window.
    [TestMethod]
    public async Task TheHostRefusesAnAddressThatKeepsFailingToAuthenticate()
    {
        using var factory = new OrchestratorApiFactory();
        var client = factory.CreateClient();
        var window = new RateLimitConfig().Unauthenticated.PermitLimit;

        for (var attempt = 0; attempt < window; attempt++)
        {
            using var unauthenticated = await PostAsync(client, TestContext.CancellationToken);
            Assert.AreEqual(HttpStatusCode.Unauthorized, unauthenticated.StatusCode, $"Attempt {attempt}.");
        }

        using var refused = await PostAsync(client, TestContext.CancellationToken);
        var error = ErrorIn(await refused.Content.ReadAsStringAsync(TestContext.CancellationToken));

        Assert.AreEqual(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.IsNotNull(refused.Headers.RetryAfter);
        Assert.AreEqual(OrchestratorErrorFilter.RateLimited, error.GetProperty("extensions").GetProperty("code").GetString());
    }

    public TestContext TestContext { get; set; } = null!;

    private static JsonElement Settings(string path)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Lembos.slnx")))
            directory = directory.Parent;

        var file = Path.Combine(
            directory?.FullName ?? throw new InvalidOperationException("Lembos.slnx was not found above the test directory."),
            path);

        return JsonDocument.Parse(
            File.ReadAllText(file),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }).RootElement.Clone();
    }

    private static JsonElement ErrorIn(string body)
    {
        // An event stream carries the document as the data of its first event.
        var document = body.TrimStart().StartsWith('{')
            ? body
            : body.Split('\n').First(line => line.StartsWith("data:", StringComparison.Ordinal))["data:".Length..];

        return JsonDocument.Parse(document).RootElement.GetProperty("errors")[0].Clone();
    }

    private static UnauthenticatedRateLimiting Unauthenticated(int permits) =>
        new(new RateLimitConfig { Unauthenticated = Window(permits) }, NullLogger<UnauthenticatedRateLimiting>.Instance);

    private static async Task<int> SendAsync(UnauthenticatedRateLimiting limiter, int outcome, Action? reached = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = "/graphql";
        context.Response.Body = new MemoryStream();

        await limiter.InvokeAsync(context, pipeline =>
        {
            reached?.Invoke();
            pipeline.Response.StatusCode = outcome;
            return Task.CompletedTask;
        });

        return context.Response.StatusCode;
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, CancellationToken ct) =>
        client.PostAsync(
            "/graphql",
            new StringContent(JsonSerializer.Serialize(new { query = "{ __typename }" }), Encoding.UTF8, "application/json"),
            ct);

    /// <summary>The schema behind a test server, with one fixed caller and the windows given.</summary>
    /// <remarks>
    /// Not the host: its endpoint authenticates, and nothing here can obtain a token. What is under test is the
    /// schema's pipeline and formatter, which this composes exactly as the host does.
    /// </remarks>
    private sealed class Api(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        /// <param name="client">The client the caller's token names, as the endpoint's authentication would set it.</param>
        public static async Task<Api> StartAsync(RateLimitConfig config, string client, CancellationToken ct)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddAuthorization();
            builder.Services.AddOrchestratorApplication();
            builder.Services.AddSingleton(config);
            builder.Services.AddScoped<ICurrentPrincipal>(_ => new Caller(Person));
            builder.AddOrchestratorGraphQL();

            var app = builder.Build();
            app.Use((context, next) =>
            {
                context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("client_id", client)], "test"));
                return next(context);
            });
            app.MapGraphQL();
            await app.StartAsync(ct);

            return new Api(app, app.GetTestClient());
        }

        public Task<HttpResponseMessage> QueryAsync(string query, string accept, CancellationToken ct, bool fromConsole = false)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/graphql")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { query }), Encoding.UTF8, "application/json")
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
            if (fromConsole)
                request.Headers.Add(ApiConsole.Header, "true");

            return client.SendAsync(request, ct);
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }

    private sealed class Caller(Guid id) : ICurrentPrincipal
    {
        public Guid? PrincipalId => id;

        public IReadOnlyCollection<Permission> Permissions => [];

        public Guid? ActorId => null;
    }
}
