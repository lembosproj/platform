using Lembos.Core.Authorization;
using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Platform.Worker.Configuration;
using Lembos.Platform.Worker.Hosting.Authentication;
using Lembos.Platform.Worker.Workflows.IdentitySync;
using Lembos.WorkflowTriggers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Temporalio.Client;
using Temporalio.Worker;

namespace Lembos.IntegrationTests.IdentitySync;

/// <summary>
/// The shipped Identity-sync workflows, and a dispatcher, running against the started platform.
/// </summary>
/// <remarks>
/// Nothing is substituted here — not the directory, not either service. The workflows read the running
/// Orchestrator and write the running Identity Server as the Directory Synchronizer, which is what makes
/// these tests evidence about the shipped authorization rather than about a harness.
/// <para>
/// A worker of the test's own, on a queue of its own, for the reason the directory sync harness has one: a
/// worker polls only the queue it was given, so the deployed worker and this one never see each other's
/// tasks. The dispatcher is pointed at that queue through
/// <see cref="WorkflowTriggerOptions.TaskQueueSuffix"/>, which exists for exactly this — a trigger's queue is
/// written from a constant shared with the Worker, and must stay a constant, so a harness needs a way to
/// redirect its own dispatch without the queue becoming a setting for everybody.
/// </para>
/// </remarks>
internal sealed class IdentitySyncHarness : IAsyncDisposable
{
    private readonly ServiceProvider _services;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _running;
    private readonly TemporalWorker _worker;

    public ITemporalClient Client { get; }

    /// <summary>The suffix this harness's queue is distinguished by; see the remarks above.</summary>
    public string QueueSuffix { get; }

    /// <summary>The management surface, authenticated, for reading back what a sync wrote.</summary>
    public HttpClient IdentityInternal =>
        _services.GetRequiredService<IHttpClientFactory>()
            .CreateClient(IdentitySyncActivities.IdentityClientName);

    private IdentitySyncHarness(
        ServiceProvider services, ITemporalClient client, TemporalWorker worker, string queueSuffix)
    {
        _services = services;
        Client = client;
        _worker = worker;
        QueueSuffix = queueSuffix;
        _running = worker.ExecuteAsync(_stopping.Token);
    }

    public static async Task<IdentitySyncHarness> StartAsync()
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Information));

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

        services.AddHttpClient(
                IdentitySyncActivities.IdentityClientName,
                client => client.BaseAddress = LembosApp.IdentityInternalListenerClient.BaseAddress)
            .WithServiceAccount(account);

        services.AddSingleton<IdentitySyncActivities>();

        var provider = services.BuildServiceProvider();

        var connection = LembosApp.TemporalConnection();
        connection.LoggerFactory = provider.GetRequiredService<ILoggerFactory>();

        var client = await TemporalClient.ConnectAsync(connection);

        var suffix = $"-it-{Guid.NewGuid():N}";

        var worker = new TemporalWorker(
            client,
            new TemporalWorkerOptions(PlatformWorkflows.IdentitySyncQueue + suffix)
                .AddWorkflow<UserProvisioningWorkflow>()
                .AddWorkflow<UserIdentitySyncWorkflow>()
                .AddWorkflow<RolePermissionsSyncWorkflow>()
                .AddWorkflow<UserActivationWorkflow>()
                .AddAllActivities(provider.GetRequiredService<IdentitySyncActivities>()));

        return new IdentitySyncHarness(provider, client, worker, suffix);
    }

    /// <summary>Starts one of this family's workflows directly and waits for it.</summary>
    /// <remarks>
    /// For the tests that are about what a workflow <em>does</em>. The ones about what a committed change
    /// <em>owes</em> go through the trigger table instead — see <c>TriggerDispatchTests</c>.
    /// </remarks>
    public Task<TResult> RunAsync<TResult>(
        string workflowType, object argument, CancellationToken cancellationToken) =>
        Client.ExecuteWorkflowAsync<TResult>(
            workflowType,
            [argument],
            new WorkflowOptions
            {
                Id = $"{workflowType}-{Guid.NewGuid():N}",
                TaskQueue = _worker.Options.TaskQueue!,
                ExecutionTimeout = TimeSpan.FromMinutes(2),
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
