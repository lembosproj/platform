using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Platform.Worker.Configuration;
using Lembos.Platform.Worker.Hosting.Authentication;
using Lembos.Platform.Worker.Workflows.DirectorySync;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;
using Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Temporalio.Client;
using Temporalio.Worker;

namespace Lembos.IntegrationTests.Synchronization;

/// <summary>
/// A directory whose membership the test decides.
/// </summary>
/// <remarks>
/// The one substitution in these tests. Everything downstream of it is the real thing — the shipped
/// activities, real service-account tokens, the running Identity Server and Orchestrator — because the
/// questions worth asking here are about what the sync <em>writes</em>, and a stub of either service would
/// answer for the stub.
/// </remarks>
internal sealed class FakeDirectorySource : IDirectorySource
{
    private IReadOnlyList<DirectoryMember> _members = [];

    public string Name => "Fake";

    /// <summary>Replaces the roster, standing in for people joining and leaving.</summary>
    public void Contains(params DirectoryMember[] members) => _members = members;

    public Task<IReadOnlyList<DirectoryMember>> ListMembersAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_members);
}

/// <summary>
/// Runs the shipped sync workflow against the started platform.
/// </summary>
/// <remarks>
/// A worker hosted by the test rather than the deployed one, because the deployed worker reads the real
/// GitHub organisation and there is no way to tell it otherwise from outside its process. Everything else is
/// composed exactly as <c>Lembos.Platform.Worker/Program.cs</c> composes it, so what runs here is what ships.
/// <para>
/// <b>On <c>Temporalio.Testing</c>:</b> not used, deliberately. Its <c>WorkflowEnvironment</c> exists to give
/// a workflow a server of its own, and a server is already running — the one the platform uses. Isolation
/// from the deployed worker comes from the task queue instead: it is unique per harness, and a worker
/// polls only the queue it was given, so the two never see each other's tasks. What
/// <c>StartTimeSkippingAsync</c> would add is skipping over timers without waiting, which is worth reaching
/// for the day a test asserts what happens when an activity exhausts its retry policy — those intervals back
/// off to ten minutes. No test here waits on a timer.
/// </para>
/// </remarks>
internal sealed class DirectorySyncHarness : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _running;
    private readonly TemporalWorker _worker;

    public FakeDirectorySource Directory { get; }

    public ITemporalClient Client { get; }

    /// <summary>
    /// The management surface, authenticated as the Worker, for reading back what a sync wrote.
    /// </summary>
    /// <remarks>
    /// Taken from the harness rather than from the fixture's <c>IdentityInternalListenerClient</c>, which carries no token: the
    /// endpoints require <c>identity:accounts:manage</c>, so an unauthenticated read answers 401 and a test
    /// asserting on it would only be proving the guard works.
    /// </remarks>
    public HttpClient IdentityInternal =>
        _services.GetRequiredService<IHttpClientFactory>()
            .CreateClient(DirectorySyncActivities.IdentityClientName);

    /// <summary>
    /// The directory name this harness syncs under.
    /// </summary>
    /// <remarks>
    /// Unique per harness, and load-bearing rather than cosmetic: it is stored as the external login's
    /// provider, so <c>GET /admin/accounts?provider=…</c> returns this test's accounts and nobody else's. The
    /// app graph is started once for the whole assembly, so a shared provider name would make every sync test
    /// see every other one's members — and the deprovisioning guard's whole subject is how many accounts a
    /// run believes it knows about.
    /// </remarks>
    public string Provider { get; } = $"Test-{Guid.NewGuid():N}";

    private DirectorySyncHarness(
        ServiceProvider services,
        ITemporalClient client,
        TemporalWorker worker,
        FakeDirectorySource directory)
    {
        _services = services;
        Client = client;
        _worker = worker;
        Directory = directory;
        _running = worker.ExecuteAsync(_stopping.Token);
    }

    public static async Task<DirectorySyncHarness> StartAsync()
    {
        var services = new ServiceCollection();

        services.AddLogging(logging => logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Information));

        var harnessDirectory = new FakeDirectorySource();
        services.AddSingleton<IDirectorySource>(harnessDirectory);

        // The module's own credentials, matching the client the app host registers and the secret LembosApp
        // pins. A token acquired here carries the Provisioner role and nothing else, which is what makes
        // these tests evidence about the shipped authorization rather than about the harness.
        //
        // Registered through the same extension the worker composes with, and keyed by the same account, so
        // what these tests exercise is the shipped wiring rather than a second copy of it that could drift.
        var account = BuiltInServiceAccounts.DirectorySynchronizer;

        var identity = new ServiceAccountsConfig
        {
            Url = LembosApp.Client.BaseAddress!.ToString(),
            Keys = { [account.ClientId] = LembosApp.MachinePrivateKey(account.ClientId) }
        };

        services.AddServiceAccount(account, identity);

        services.AddOrchestratorInternalGraphQLClient(
            LembosApp.OrchestratorInternalListenerClient.BaseAddress!.ToString(),
            client => client.WithServiceAccount(account));

        // The management surface, on the port the app host binds it to and does not publish. Addressed
        // through the fixture's client so the test cannot accidentally reach it on the public listener —
        // which AdminEndpointTests asserts returns 404 there.
        services.AddHttpClient(
                DirectorySyncActivities.IdentityClientName,
                client => client.BaseAddress = LembosApp.IdentityInternalListenerClient.BaseAddress)
            .WithServiceAccount(account);

        services.AddSingleton<DirectorySyncActivities>();

        var provider = services.BuildServiceProvider();

        var connection = LembosApp.TemporalConnection();
        connection.LoggerFactory = provider.GetRequiredService<ILoggerFactory>();

        var client = await TemporalClient.ConnectAsync(connection);

        return new DirectorySyncHarness(
            provider,
            client,
            new TemporalWorker(
                client,
                new TemporalWorkerOptions($"integration-sync-{Guid.NewGuid():N}")
                    .AddWorkflow<DirectorySyncWorkflow>()
                    .AddAllActivities(provider.GetRequiredService<DirectorySyncActivities>())),
            harnessDirectory);
    }

    /// <summary>
    /// Runs one sync to completion and returns what it did.
    /// </summary>
    /// <remarks>
    /// The guard thresholds are the shipped defaults, passed the way the scheduler passes them. The tests
    /// pick roster sizes against those numbers rather than tuning them, so what they assert is the behaviour
    /// a deployment gets rather than a threshold chosen to make the test pass.
    /// </remarks>
    public Task<DirectorySyncResult> SyncAsync(CancellationToken cancellationToken) =>
        Client.ExecuteWorkflowAsync(
            (DirectorySyncWorkflow workflow) =>
                workflow.RunAsync(new DirectorySyncRequest(Provider, new DeprovisioningGuardConfig())),
            new WorkflowOptions
            {
                // A fresh id per run. The production id is stable per provider so two scheduled runs cannot
                // overlap; here each run is a separate assertion and reusing the id would fail the second one
                // as already-completed.
                Id = $"{DirectorySyncWorkflow.WorkflowIdFor(Provider)}-{Guid.NewGuid():N}",
                TaskQueue = _worker.Options.TaskQueue!,
                ExecutionTimeout = TimeSpan.FromMinutes(2),

                // Carried on the RPC options rather than as an argument: the SDK has no cancellable overload
                // of ExecuteWorkflowAsync, so this is what stops a run from outliving the test that started
                // it. ExecutionTimeout is the server-side half — it bounds the workflow itself, which the
                // client abandoning the call would otherwise leave running.
                Rpc = new RpcOptions { CancellationToken = cancellationToken }
            });

    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();

        try
        {
            await _running;
        }
        catch (OperationCanceledException)
        {
            // The documented way a worker stops.
        }

        _worker.Dispose();
        _stopping.Dispose();
        await _services.DisposeAsync();
    }
}
