using System.Net;
using System.Text;
using System.Text.Json;
using HotChocolate.Execution;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// Whether the host starts and serves.
/// <para>
/// This file exists because two startup defects got past 819 tests. The composition tests build a container
/// over the two <c>Add*</c> extensions and substitute their own <c>ICurrentPrincipal</c>, so they never
/// exercised the host's <em>own</em> registrations: <c>HttpCurrentPrincipal</c> had an internal constructor
/// the container could not use, and authorization services were registered only when an Identity section was
/// present while every route required a policy. Both are invisible until something builds the real host.
/// </para>
/// <para>
/// The GraphQL move added a third of exactly this type, which is why the file is still here in its new
/// shape: <c>AddErrorFilter</c> registers the filter with the application container as well as Hot
/// Chocolate's schema container, and the host builds with <c>ValidateOnBuild</c>. A dependency registered
/// only in the schema container built a schema perfectly well in isolation and refused to start a host.
/// </para>
/// </summary>
[TestClass]
public class HostStartupTests
{
    private OrchestratorApiFactory _factory = null!;

    [TestInitialize]
    public void Setup() => _factory = new OrchestratorApiFactory();

    [TestCleanup]
    public void Cleanup() => _factory.Dispose();

    // Why: building the host is the assertion. It resolves the real principal implementation, composes the
    // schema, and constructs every permission policy the schema's fields declare — none of which the
    // container tests reach.
    //
    // Asked of the host's own container rather than over HTTP, because the endpoint refuses an
    // unauthenticated caller and nothing here can obtain a token. That is the stronger check anyway: the
    // schema composing inside the container the host actually built, under ValidateOnBuild, is exactly the
    // thing a schema built in isolation cannot tell you.
    [TestMethod]
    public async Task TheHostStartsAndComposesItsSchema()
    {
        // Forces the host to build; the factory is lazy until a client exists.
        _ = _factory.CreateClient();

        var executor = await _factory.Services
            .GetRequiredService<IRequestExecutorProvider>()
            .GetExecutorAsync(cancellationToken: TestContext.CancellationToken);

        Assert.AreEqual("Query", executor.Schema.QueryType.Name);
        Assert.Contains(
            field => field.Name == "apis", executor.Schema.QueryType.Fields,
            "The schema composed but has no fields on it, which is what an empty AddGraphQLTypes() looks like.");
    }

    // Why: 401 and not 500. Every field requires a permission policy, so if authorization services were
    // missing the host would either fail to start or fault on first request — and a fault reads as a server
    // bug rather than as a missing credential. The endpoint refuses before parsing, so this holds for a
    // request that is not even valid GraphQL.
    [TestMethod]
    public async Task AnUnauthenticatedRequestIsRefusedRatherThanFaulting()
    {
        var client = _factory.CreateClient();

        var response = await Query(client, "{ apis { items { id } } }");

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Why: a mutation is a different code path from a query — a POST body carrying a write, refused at the
    // same gate. Writes share one endpoint with reads, so "writes are refused too" is not implied by any
    // routing and has to be asserted separately.
    [TestMethod]
    public async Task AnUnauthenticatedMutationIsRefused()
    {
        var client = _factory.CreateClient();

        var response = await Query(client, "mutation { __typename }");

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Why: the headers are middleware rather than an endpoint filter precisely so they are also on responses
    // no endpoint produced. A 404 from an unmatched route is the case that proves it.
    [TestMethod]
    public async Task SecurityHeadersAreOnResponsesNoEndpointProduced()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/does-not-exist", TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        Assert.IsTrue(response.Headers.Contains("X-Content-Type-Options"));
        Assert.IsTrue(response.Headers.Contains("Content-Security-Policy"));
    }

    // Why: this used to fail open. AddDefaultCors treated an absent value as AllowAnyOrigin, and the app host
    // sent the setting only to Identity — so the Orchestrator ran with a wildcard policy in every environment.
    // The factory below configures no origins, which is exactly the deployment that used to be wide open.
    [TestMethod]
    public async Task AnUnlistedOriginIsNotGrantedCrossOriginAccess()
    {
        var client = _factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/does-not-exist");
        request.Headers.Add("Origin", "https://attacker.example");

        var response = await client.SendAsync(request, TestContext.CancellationToken);

        Assert.IsFalse(
            response.Headers.Contains("Access-Control-Allow-Origin"),
            "An unconfigured host granted cross-origin access to an origin nobody listed.");
    }

    // Why: the preflight is the request a browser actually sends before a cross-origin POST, and it is
    // answered by the CORS middleware rather than by any endpoint — so it is a separate path from the one
    // above and refusing it is not implied by refusing that one.
    [TestMethod]
    public async Task AnUnlistedOriginIsRefusedAtPreflight()
    {
        var client = _factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Options, "/graphql");
        request.Headers.Add("Origin", "https://attacker.example");
        request.Headers.Add("Access-Control-Request-Method", "POST");

        var response = await client.SendAsync(request, TestContext.CancellationToken);

        Assert.IsFalse(
            response.Headers.Contains("Access-Control-Allow-Origin"),
            "A preflight from an unlisted origin was granted.");
    }

    private Task<HttpResponseMessage> Query(HttpClient client, string query) =>
        client.PostAsync(
            "/graphql",
            new StringContent(
                JsonSerializer.Serialize(new { query }),
                Encoding.UTF8,
                "application/json"),
            TestContext.CancellationToken);

    public TestContext TestContext { get; set; } = null!;
}

/// <summary>
/// The API host, started for tests.
/// <para>
/// Migrations are skipped and the connection string is a placeholder: this asserts that the host <em>composes
/// and serves</em>, which needs no database. Asserting behaviour against a real schema is a different test at
/// a different cost, and conflating them would put a container in the way of the cheap check.
/// </para>
/// </summary>
internal sealed class OrchestratorApiFactory : WebApplicationFactory<Program>
{
    static OrchestratorApiFactory()
    {
        // Read from the environment by the migration hosted service, before any configuration exists.
        Environment.SetEnvironmentVariable("LEMBOS_SKIP_MIGRATIONS", "1");

        // Also the environment rather than ConfigureAppConfiguration, and for the same reason: Program.cs
        // reads builder.Configuration while the builder is still being composed, which is before the
        // factory's configuration callbacks are applied.
        //
        // appsettings declares the Identity section — issuer, audience, client id — while the client secret
        // is injected by the app host, which is not running here. The host requires it rather than falling
        // back to the authenticate-nobody scheme, because a deployment that forgot the secret should fail at
        // startup instead of booting into something that refuses every request and looks like a broken
        // Identity. Supplied here so these tests exercise the configured path, which is the one production
        // takes; nothing introspects, because nothing authenticates.
        Environment.SetEnvironmentVariable("Identity__ClientSecret", "startup-tests-only");

        // Same reason again: AddTemporalClient reads the connection string during composition. Nothing dials
        // it here — the client connects on first use and these tests start no workflow — so an address that
        // resolves to nothing is enough to prove the host composes with a client registered. A host that
        // reached Temporal at startup would need a container, which is the cost this whole fixture avoids.
        Environment.SetEnvironmentVariable("ConnectionStrings__temporal", "localhost:7233");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                // Present so the Npgsql registration succeeds. Nothing connects, because nothing queries.
                ["ConnectionStrings:orchestrator-db"] =
                    "Host=localhost;Port=5432;Database=composition-only;Username=none;Password=none"
            }));
    }
}
