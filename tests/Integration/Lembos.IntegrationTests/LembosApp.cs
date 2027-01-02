extern alias apphost;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Aspire.Hosting.Testing;
using Lembos.Core.Authorization;
using Lembos.Identity.Client;
using Lembos.Orchestrator.Infrastructure.Persistence.Seeding;
using Lembos.ServiceDefaults.Temporal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using Temporalio.Client;

namespace Lembos.IntegrationTests;

/// <summary>
/// The whole platform, started once for the whole assembly.
/// <para>
/// Started rather than stubbed because the questions these tests ask — what claims a token carries, whether
/// introspection narrows them, whether an account can sign in — are answered by OpenIddict against a real
/// database and a real client registration. A fixture that faked either would assert the fake.
/// </para>
/// <para>
/// Once per assembly, not per test: this brings up Postgres, Redis and Temporal, which is far too expensive
/// to repeat. Tests that need isolation must therefore create their own accounts and clients rather than
/// assume an empty database.
/// </para>
/// </summary>
[TestClass]
public static class LembosApp
{
    private static DistributedApplication? _app;

    /// <summary>The bootstrap administrator, whose password this fixture pins so a test can sign in as them.</summary>
    /// <remarks>
    /// Signing in as a person is the only way to get a subject token, which delegation needs and which the
    /// ownership tests need in order to be about a principal with group membership rather than about a machine.
    /// </remarks>
    public const string AdminEmail = "admin@lembos.local";

    public const string AdminPassword = "Pa$$word123";

    private const string AdminPasswordParameter = "identity-admin-password";

    /// <summary>
    /// One key pair per declared machine, minted when the fixture loads: the public half goes to the app host
    /// as the parameter the setup tool would have derived, the private half signs the assertions these tests
    /// authenticate machines with.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, RSA> MachineKeys =
        BuiltInServiceAccounts.All.ToDictionary(account => account.ClientId, _ => RSA.Create(2048), StringComparer.Ordinal);

    /// <summary>The private key a declared machine signs with, as the Worker reads it from configuration.</summary>
    public static string MachinePrivateKey(string clientId) => MachineKeys[clientId].ExportPkcs8PrivateKeyPem();

    /// <summary>
    /// A declared machine's credential: an assertion signed with the key minted for it, which is how every
    /// machine authenticates, since no service account has a secret.
    /// </summary>
    public static ClientCredential Machine(string clientId) =>
        ClientCredential.Key(clientId, SigningKey.FromPem(MachinePrivateKey(clientId)));

    /// <summary>The Identity Server's token endpoint, through the gateway <see cref="Client"/> is addressed at.</summary>
    public static TokenClient Tokens => new(Client, Client.BaseAddress!);

    /// <summary>A declared machine's own token, as the Worker asks for it.</summary>
    public static Task<TokenResponse> MachineTokenAsync(string clientId, CancellationToken cancellationToken) =>
        Tokens.RequestAsync(Machine(clientId), TokenGrant.ClientCredentials(TokenGrant.PlatformScope), cancellationToken);

    /// <summary>
    /// An HTTP client addressed at the Identity Server, through the gateway it is published behind.
    /// </summary>
    /// <remarks>
    /// Through the gateway rather than at the endpoint the host allocated, because that endpoint is plain
    /// HTTP now — TLS terminates once, at the gateway — and OpenIddict refuses every <c>/connect</c> request
    /// that did not arrive over HTTPS. A client addressed at the service directly gets
    /// <c>"This server only accepts HTTPS requests."</c> from the token endpoint, which reads as a broken
    /// grant rather than as the wrong address.
    /// <para>
    /// It is also the address a browser uses, so these tests ask their questions of the same surface a person
    /// would reach.
    /// </para>
    /// </remarks>
    public static HttpClient Client { get; private set; } = null!;

    /// <summary>The Identity Server's internal listener, which nothing publishes: its account and mail surface.</summary>
    public static HttpClient IdentityInternalListenerClient { get; private set; } = null!;

    /// <summary>
    /// The Identity Server at the plain-HTTP listener the host allocated it, behind no gateway.
    /// </summary>
    /// <remarks>
    /// For the one test that has to be somebody other than the loopback address. The gateway writes
    /// <c>X-Forwarded-For</c> itself, so through it every test is the same client and shares one rate-limit
    /// budget; at the listener, a request from the loopback — the one source a Development host trusts — may
    /// carry its own forwarded headers, and so its own address. <c>X-Forwarded-Proto: https</c> has to come
    /// with it, or OpenIddict refuses the <c>/connect</c> request as plain HTTP.
    /// </remarks>
    public static HttpClient IdentityListenerClient { get; private set; } = null!;

    /// <summary>The Orchestrator at its plain-HTTP listener, for a test that has to be an address of its own.</summary>
    /// <remarks>See <see cref="IdentityListenerClient"/> for why the gateway cannot be that.</remarks>
    public static HttpClient OrchestratorListenerClient { get; private set; } = null!;

    /// <summary>The Portal at its plain-HTTP listener, as an address of its own, following no redirect.</summary>
    /// <remarks>
    /// No redirects, because what the Portal answers a sign-in with is a redirect to Identity's public origin, and
    /// the question is what the Portal answered rather than what Identity does next.
    /// </remarks>
    public static HttpClient PortalListenerClient { get; private set; } = null!;

    /// <summary>The Orchestrator API.</summary>
    public static HttpClient OrchestratorClient { get; private set; } = null!;

    /// <summary>The Orchestrator's internal listener: the internal schema, which only it serves (ADR009).</summary>
    public static HttpClient OrchestratorInternalListenerClient { get; private set; } = null!;

    /// <summary>The Portal, for asserting what a browser is served.</summary>
    public static HttpClient PortalClient { get; private set; } = null!;

    /// <summary>The MCP server, as an AI tool reaches it.</summary>
    public static HttpClient McpClient { get; private set; } = null!;

    /// <summary>The port the gateway serves HTTPS on for this run.</summary>
    /// <remarks>
    /// Chosen here rather than taken from the contract's default, for the same reason this fixture moves the
    /// containers off theirs: the contract names 8433 because a developer has to be able to type it, and a
    /// developer with the app host running is holding it. Passed to the host on its command line, which is
    /// the one channel that reaches configuration before <c>PlatformConfiguration.Load</c> reads it.
    /// </remarks>
    private static int _gatewayHttpsPort;

    /// <summary>
    /// The origin a browser would reach a component on — the same string its issuer, redirect URIs and CORS
    /// policy were written against.
    /// </summary>
    public static Uri PublicOrigin(string component) =>
        new($"https://{component}.dev.localhost:{_gatewayHttpsPort.ToString(CultureInfo.InvariantCulture)}");

    /// <summary>A client addressed at a component the way anything outside the platform would address it.</summary>
    /// <remarks>
    /// Deliberately a stock client with no certificate callback: <c>*.dev.localhost</c> resolves to the
    /// loopback address on its own and the development certificate covers it, so validation succeeding is
    /// part of what these tests assert rather than something they have to arrange around.
    /// </remarks>
    private static HttpClient PublicClient(string component) =>
        new() { BaseAddress = PublicOrigin(component), Timeout = TimeSpan.FromMinutes(2) };

    /// <summary>The Orchestrator's database, for asserting what a flow actually wrote.</summary>
    public static string OrchestratorConnectionString { get; private set; } = null!;

    /// <summary>
    /// Identity's database, for the account facts its API does not return.
    /// </summary>
    /// <remarks>
    /// <c>DirectoryProvider</c> in particular: it is what the unlink and password guards key on, and it is
    /// deliberately not part of any response — nothing outside Identity has a reason to read it, and the
    /// guards that consult it live inside the process.
    /// </remarks>
    public static string IdentityConnectionString { get; private set; } = null!;

    /// <summary>
    /// The Temporal server's <c>host:port</c>, so a test can host a worker of its own.
    /// </summary>
    /// <remarks>
    /// Used by the sync tests to run the shipped workflow on a task queue nobody else serves. The deployed
    /// worker is connected to the same server, so a test sharing its queue would have its activities
    /// executed by that process — against the real directory, with none of the test's substitutions.
    /// </remarks>
    public static string TemporalTarget { get; private set; } = null!;

    /// <summary>
    /// The client certificate the services present to Temporal, and the CA its frontend chains to: the frontend
    /// requires mutual TLS here as in a cluster, so a test's own worker presents the platform's certificate too.
    /// </summary>
    public static TlsOptions TemporalTls { get; private set; } = null!;

    /// <summary>
    /// How a test connects to the platform's Temporal: with the services' own payload converter, so what a test
    /// starts or reads is encoded the way the services encode it.
    /// </summary>
    public static TemporalClientConnectOptions TemporalConnection() =>
        new(TemporalTarget) { Namespace = "default", Tls = TemporalTls, DataConverter = TemporalPayloads.DataConverter };

    /// <summary>
    /// The AWS emulator's S3-compatible endpoint, for the stores that write to a bucket — run transcripts in the
    /// chart's external mode.
    /// </summary>
    public static Uri AwsEmulator { get; private set; } = null!;

    /// <summary>
    /// The Azure emulator's endpoint, which serves Blob Storage for the stores that write to a container — run
    /// transcripts in the chart's external mode on Azure.
    /// </summary>
    public static Uri AzureEmulator { get; private set; } = null!;

    /// <summary>MailPit's web API, where what the platform sent can be read back.</summary>
    public static Uri MailPit { get; private set; } = null!;

    [AssemblyInitialize]
    public static async Task StartAsync(TestContext context)
    {
        _gatewayHttpsPort = FreeTcpPort();

        // The gateway's two ports, settled before the host reads its contract. Everything behind the gateway
        // is allocated a port by the host and needs no such treatment; the gateway is the exception because
        // it is the one resource whose address is written into other services' settings as a constant.
        //
        // The administrator rule off, stated rather than left to the environment the testing host launches
        // under: these tests sign the seeded administrator in with its password alone — through the password
        // grant, which cannot carry a code, and through the sign-in form — and the rule's own paths are
        // Identity's tests, against a store they can enrol in.
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<apphost::Projects.Lembos_AppHost>(
            [
                $"--platform:gateway:httpPort={FreeTcpPort().ToString(CultureInfo.InvariantCulture)}",
                $"--platform:gateway:httpsPort={_gatewayHttpsPort.ToString(CultureInfo.InvariantCulture)}",
                "--platform:userManagement:secondFactor:requiredForAdministrators=false",
                // Both emulators, whatever the sample is seeded in: the transcript tests write to S3 and to Azure
                // blobs directly.
                "--Emulators:Also:0=aws",
                "--Emulators:Also:1=azure",
                // A workspace of its own, beside the developer's. Sharing theirs, this suite's Worker ran inits
                // into the provider cache a developer's running platform was applying out of, and its runs into
                // the same run directory; under .lembos still, so it is ignored and its caches survive a rerun.
                $"--LocalWorkspace={Path.Combine(RepositoryRoot(), ".lembos", "integration-tests")}"
            ],
            context.CancellationToken);

        // ── Isolation from a developer's own running app host ──
        //
        // The AppHost is written for someone working on the platform: its containers are persistent so a
        // restart does not re-seed Postgres, and several of them bind fixed ports because a human needs to
        // find them — MailPit on 8025, the AWS emulator on 4566, and Identity's internal listener.
        //
        // None of that is right for a test run, and the two collide badly. `aspire start` in one terminal and
        // this suite in another compete for the same ports and adopt each other's containers; the failure is
        // not a clean "address in use" but a run that takes five minutes and is killed part way through, which
        // reads as a broken test rather than as two app hosts fighting.
        //
        // So: session lifetime, and let the host allocate every port it can.
        foreach (var container in builder.Resources.OfType<ContainerResource>())
        {
            builder.CreateResourceBuilder(container).WithLifetime(ContainerLifetime.Session);

            foreach (var endpoint in container.Annotations.OfType<EndpointAnnotation>())
            {
                // Null means "choose one". The target port is left alone: it is the port inside the
                // container, which nothing outside this network can collide with.
                endpoint.Port = null;
            }
        }

        // Set explicitly rather than left to resolve: the app host generates these on first run and keeps them
        // in user secrets, so the value a test run gets depends on the machine — whatever a developer's last run
        // stored, or a fresh one on a clean runner. Every credential is listed, so a run never mixes the two:
        // the two web clients' secrets, and a key pair per declared machine whose public half Identity
        // registers and whose private half these tests sign with.
        builder.Configuration["Parameters:orchestrator-client-secret"] = "integration-tests-only";
        builder.Configuration["Parameters:portal-client-secret"] = "integration-tests-only";

        foreach (var (clientId, key) in MachineKeys)
        {
            builder.Configuration[$"Parameters:{clientId}-private-key-pem"] = key.ExportPkcs8PrivateKeyPem();
            builder.Configuration[$"Parameters:{clientId}-public-key-pem"] = key.ExportSubjectPublicKeyInfoPem();
        }

        // The bootstrap administrator's password, for the same reason and with one more consequence: it is a
        // generated parameter, so without this the account is seeded with whatever this machine's user secrets
        // happen to hold. Every test that signs in as a person then failed with "The username or password is
        // invalid" — which reads as a broken password grant rather than as a fixture that never set the
        // password it posts.
        builder.Configuration[$"Parameters:{AdminPasswordParameter}"] = AdminPassword;

        // Delegation cannot be tested without a subject token, and a subject token needs a user. The password
        // grant is the only way to get one without driving a browser through the authorization-code flow, so
        // it is enabled here and only here — it stays off in every real deployment, which is why these are
        // overrides on the resource rather than entries in appsettings.
        var identity = builder.Resources.OfType<DotnetProjectResource>().Single(resource => resource.Name == "identity");

        // Identity's internal listener is one of the two ports the loop above cannot move.
        //
        // It is declared unproxied, so the host port *is* the port the process binds, and the process learns
        // it from Internal__Port. The two therefore have to be changed together — and they have to be changed,
        // because 8430 is fixed in the AppHost and a developer's running app host is already holding it.
        var identityPort = FreeTcpPort();

        foreach (var endpoint in identity.Annotations.OfType<EndpointAnnotation>()
                     .Where(endpoint => endpoint.Name == "internal"))
        {
            endpoint.Port = identityPort;
            endpoint.TargetPort = identityPort;
        }

        builder.CreateResourceBuilder(identity)
            .WithEnvironment("Internal__Port", identityPort.ToString(CultureInfo.InvariantCulture))
            .WithEnvironment("Identity__Login__AllowPasswordGrant", "true")
            // Appended to the portal client's two configured grants, so it can redeem a password grant.
            .WithEnvironment("OpenIdConnect__Applications__portal__GrantTypes__2", "password")
            // Every request in this run comes from one address, and the Portal's browser tests open sign-in pages a
            // person would open a few times a day. Under the 20 a minute a person is allowed, they spent the window
            // and the header and device sign-in tests after them were answered 429. The token endpoint's budgets,
            // which RateLimitTests asserts, are left as they are.
            .WithEnvironment("Identity__RateLimit__Interactive__PermitLimit", "1000");

        // The other: the Orchestrator's internal listener, moved for the same reason. 8431 is fixed in the AppHost, a
        // developer's running app host holds it, and the process learns it from Internal__Port.
        var orchestratorPort = FreeTcpPort();

        // Sample data on, stated here rather than inherited. The Orchestrator turns it on for Development
        // too, but which environment the testing host launches under is not this suite's decision — and a
        // seeding test that silently asserted nothing when that changed would be worse than no test.
        var orchestrator = builder.Resources.OfType<DotnetProjectResource>()
            .Single(resource => resource.Name == "orchestrator");

        foreach (var endpoint in orchestrator.Annotations.OfType<EndpointAnnotation>()
                     .Where(endpoint => endpoint.Name == "internal"))
        {
            endpoint.Port = orchestratorPort;
            endpoint.TargetPort = orchestratorPort;
        }

        // Run transcripts in a directory of this run's own. The app host keeps them beside a developer's run
        // workspace, and what this run's Orchestrator writes there is encrypted under a key ring that goes with
        // its containers — files nobody could read again, left in the developer's checkout.
        builder.CreateResourceBuilder(orchestrator)
            .WithEnvironment("Internal__Port", orchestratorPort.ToString(CultureInfo.InvariantCulture))
            .WithEnvironment("SampleData__Enabled", "true")
            .WithEnvironment("Transcripts__Directory", TranscriptDirectory);

        _app = await builder.BuildAsync(context.CancellationToken);

        // Bounded, like every wait below. A clean CI runner pulls every image before anything starts, which is
        // why this is generous — and why it is bounded at all: unbounded, a start that never finishes holds
        // the job until the runner cancels it, and the step log says nothing about what it was waiting for.
        using (var starting = new CancellationTokenSource(StartTimeout))
            await _app.StartAsync(starting.Token);

        // Identity migrates and seeds its database before reporting healthy, and the seeding is what
        // registers the OAuth clients these tests authenticate as. Waiting for "running" instead would race
        // the seeder and fail intermittently on the first test to ask for a token.
        await WaitHealthyAsync("identity");

        // The gateway before any client addressed through it. It waits for all three services itself, so
        // reaching it healthy also means they are — and until it routes, every URL below names an origin
        // nothing is listening on.
        await WaitHealthyAsync("gateway");

        Client = PublicClient("identity");

        // The management surface listens on its own port. Reaching it needs a client addressed at that
        // endpoint; the public one above must not serve these routes at all, which is what
        // AdminEndpointTests asserts.
        IdentityInternalListenerClient = _app.CreateHttpClient("identity", "internal");
        IdentityListenerClient = _app.CreateHttpClient("identity", "http");
        OrchestratorListenerClient = _app.CreateHttpClient("orchestrator", "http");
        PortalListenerClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = _app.GetEndpoint("portal", "http")
        };

        await WaitHealthyAsync("orchestrator");

        OrchestratorClient = PublicClient("orchestrator");

        // The internal schema answers on the internal listener alone, which the gateway does not publish — what
        // InternalListenerTests asserts.
        OrchestratorInternalListenerClient = _app.CreateHttpClient("orchestrator", "internal");

        // Waited on, though no test calls it directly.
        //
        // The Portal is the one host whose composition nothing here exercised: it owns no database, serves no
        // API, and every assertion in this suite goes to Identity or the Orchestrator. So its container could
        // fail to build — a Data Protection key ring it cannot reach, a middleware ordering that throws — and
        // the whole suite would stay green while the actual user-facing application refused to start.
        await WaitHealthyAsync("portal");

        PortalClient = PublicClient("portal");

        await WaitHealthyAsync("mcp");

        McpClient = PublicClient("mcp");

        OrchestratorConnectionString = await _app.GetConnectionStringAsync("orchestrator-db", context.CancellationToken)
            ?? throw new InvalidOperationException("The app host did not supply an orchestrator-db connection.");

        IdentityConnectionString = await _app.GetConnectionStringAsync("identity-db", context.CancellationToken)
            ?? throw new InvalidOperationException("The app host did not supply an identity-db connection.");

        TemporalTarget = await _app.GetConnectionStringAsync("temporal", context.CancellationToken)
            ?? throw new InvalidOperationException("The app host did not supply a temporal connection.");

        TemporalTls = new TlsOptions
        {
            ServerRootCACert = await ParameterBytesAsync("temporal-ca-certificate-pem", context.CancellationToken),
            ClientCert = await ParameterBytesAsync("temporal-client-certificate-pem", context.CancellationToken),
            ClientPrivateKey = await ParameterBytesAsync("temporal-client-private-key-pem", context.CancellationToken)
        };

        AwsEmulator = _app.GetEndpoint("floci-aws", "aws");
        AzureEmulator = _app.GetEndpoint("floci-az", "azure");
        MailPit = _app.GetEndpoint("smtp", "http");

        // Kept after migrations moved to the host's starting phase, where they now complete before Kestrel
        // binds — so this should return on its first attempt. It stays because it is the assertion that the
        // ordering still holds: "healthy" used to mean "answering requests", not "migrated", and the way
        // that regresses is silent. If this ever spends time in its retry loop again, something has put the
        // schema back behind the listener.
        await WaitForSeedAsync(TimeSpan.FromMinutes(2), context.CancellationTokenSource.Token);
    }

    private static async Task<byte[]> ParameterBytesAsync(string name, CancellationToken cancellationToken)
    {
        var parameter = _app!.Services.GetRequiredService<DistributedApplicationModel>().Resources
            .OfType<ParameterResource>()
            .Single(resource => resource.Name == name);

        return Encoding.ASCII.GetBytes(await parameter.GetValueAsync(cancellationToken)
                                       ?? throw new InvalidOperationException($"The {name} parameter has no value."));
    }

    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan HealthyTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Waits for a resource to report healthy, and when it does not, fails with what every unhealthy
    /// resource said.
    /// </summary>
    /// <remarks>
    /// The resource waited on is rarely the one at fault: Identity waits for Temporal, and the gateway for all
    /// three services, so "identity never became healthy" is usually something further down. The logs of the
    /// resources that are not healthy are what name it, and on a CI runner nothing else would show them —
    /// the testing host collects resource output but prints none of it.
    /// </remarks>
    private static async Task WaitHealthyAsync(string resource)
    {
        try
        {
            await _app!.ResourceNotifications.WaitForResourceHealthyAsync(resource).WaitAsync(HealthyTimeout);
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException(
                $"'{resource}' was not healthy after {HealthyTimeout.TotalMinutes} minutes.\n"
                + await DescribeUnhealthyAsync(),
                exception);
        }
    }

    private static async Task<string> DescribeUnhealthyAsync()
    {
        var model = _app!.Services.GetRequiredService<DistributedApplicationModel>();
        var logs = _app.Services.GetRequiredService<ResourceLoggerService>();
        var report = new StringBuilder();

        foreach (var resource in model.Resources)
        {
            if (!_app.ResourceNotifications.TryGetCurrentState(resource.Name, out var state)
                || state.Snapshot.HealthStatus == HealthStatus.Healthy)
            {
                continue;
            }

            report.AppendLine(CultureInfo.InvariantCulture,
                $"── {resource.Name}: state {state.Snapshot.State?.Text ?? "unknown"}, "
                + $"health {state.Snapshot.HealthStatus?.ToString() ?? "none"}, "
                + $"exit code {state.Snapshot.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "none"}");

            // The tail only: a container that crash-loops repeats itself, and what failed is at the end.
            var lines = new Queue<string>();
            await foreach (var batch in logs.GetAllAsync(resource.Name))
            {
                foreach (var line in batch)
                {
                    lines.Enqueue(line.Content);
                    if (lines.Count > 40)
                        lines.Dequeue();
                }
            }

            foreach (var line in lines)
                report.Append("   ").AppendLine(line);
        }

        return report.Length == 0 ? "Every other resource reports healthy." : report.ToString();
    }

    /// <summary>A port nothing is listening on, as of now.</summary>
    /// <remarks>
    /// Racy in principle — the port is released before anything binds it — and adequate in practice, which is
    /// the usual bargain for this. The alternative is holding the socket open until the app host wants it, and
    /// there is no point in the Aspire lifecycle where a test can hand one over.
    /// </remarks>
    /// <summary>The repository the suite runs from, found by walking up to the solution file.</summary>
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Lembos.slnx")))
                return directory.FullName;
        }

        throw new InvalidOperationException("Lembos.slnx was not found above the test directory.");
    }

    internal static int FreeTcpPort()
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        return ((IPEndPoint)listener.LocalEndPoint!).Port;
    }

    private static async Task WaitForSeedAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                await using var connection = new NpgsqlConnection(OrchestratorConnectionString);
                await connection.OpenAsync(cancellationToken);

                // The sample's root group as well as the platform principal: the sample is the last thing seeded, a
                // second or more after the principal, and the orchestrator reports healthy once its process runs —
                // so a test asking at once found the platform's own rows and none of the sample's.
                await using var command = new NpgsqlCommand(
                    """
                    SELECT (SELECT COUNT(*) FROM "Principals" WHERE "Id" = @id)
                         + (SELECT COUNT(*) FROM "Groups" WHERE "Name" = @root)
                    """, connection);
                command.Parameters.AddWithValue("id", PlatformPrincipal.Id);
                command.Parameters.AddWithValue("root", Northwind.RootGroup);

                if ((long)(await command.ExecuteScalarAsync(cancellationToken))! >= 2)
                    return;
            }
            catch (PostgresException)
            {
                // The table does not exist yet. Migrations are still running.
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    [AssemblyCleanup]
    public static async Task StopAsync(TestContext testContext)
    {
        if (_app is null)
            return;

        await Portal.PortalBrowser.CloseAsync();

        // Bounded, so a container that will not stop fails the cleanup instead of holding the job open. The
        // session-lifetime containers go with the runner either way.
        await _app.DisposeAsync().AsTask().WaitAsync(StopTimeout, testContext.CancellationToken);

        if (Directory.Exists(TranscriptDirectory))
            Directory.Delete(TranscriptDirectory, recursive: true);
    }

    /// <summary>Where this run's Orchestrator keeps run transcripts, removed with it.</summary>
    private static readonly string TranscriptDirectory =
        Path.Combine(Path.GetTempPath(), "lembos-integration-transcripts", Guid.NewGuid().ToString("N"));
}
