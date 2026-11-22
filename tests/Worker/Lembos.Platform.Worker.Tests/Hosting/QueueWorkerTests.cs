using Lembos.Core.Authorization;
using Lembos.Core.Organization;
using Lembos.Identity.Client;
using Lembos.Platform.Worker.Configuration;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Lembos.Platform.Worker.Workflows.DirectorySync.Configuration;
using Lembos.Platform.Worker.Workflows.Drift.Configuration;
using Lembos.Platform.Worker.Workflows.Liveness.Configuration;
using Lembos.Platform.Worker.Workflows.Notifications.Configuration;
using Lembos.Platform.Worker.Workflows.Retention.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Temporalio.Extensions.Hosting;
using Temporalio.Extensions.OpenTelemetry;

namespace Lembos.Platform.Worker.Tests.Hosting;

/// <summary>
/// What the host refuses to start with, and what each worker ends up holding.
/// </summary>
/// <remarks>
/// This process hosts several workflow families and authenticates as a different service account for each,
/// which is a separation with no runtime symptom when it breaks: a worker using the wrong identity does not
/// fail, it succeeds with authority it should not have had, and a queue served twice picks its identity by a
/// race. Neither shows up in a log. So the checks are made at startup and asserted here.
/// </remarks>
[TestClass]
public sealed class QueueWorkerTests
{
    /// <summary>One private key for every account under test: what is being exercised is composition, not signing.</summary>
    private static readonly string TestKey = System.Security.Cryptography.RSA.Create(2048).ExportPkcs8PrivateKeyPem();

    private static ServiceAccountsConfig Identity(params BuiltInServiceAccount[] accounts) =>
        new()
        {
            Url = "https://identity.test",
            Keys = accounts.ToDictionary(account => account.ClientId, _ => TestKey)
        };

    /// <summary>
    /// The whole configuration the host composes from, around the identity a test is exercising.
    /// </summary>
    /// <remarks>
    /// The host takes the configuration rather than the identity alone, so that each worker can be handed
    /// its own account paired with what it needs — which is the thing these tests are about.
    /// </remarks>
    private static WorkerConfiguration Configuration(ServiceAccountsConfig identity) =>
        new(identity,
            new PlatformServicesConfig
            {
                OrchestratorInternal = "https://orchestrator.test",
                IdentityInternal = "https://identity.test"
            },
            new DirectorySources(),
            new DirectoryRoleBindingsConfig(),
            new DirectorySyncScheduleConfig(),
            new DeprovisioningGuardConfig(),
            new UserManagementConfig(),
            new WorkspaceConfig(),
            new CapacityConfig(),
            new LivenessConfig(),
            new ToolchainConfig(),
            new TranscriptRetentionConfig(),
            new AuditRetentionConfig(),
            new DriftSweepConfig(),
            new NotificationsConfig(),
            new MailConfig());

    private sealed class FakeWorker(string taskQueue, BuiltInServiceAccount account) : IQueueWorker
    {
        public string TaskQueue => taskQueue;

        public BuiltInServiceAccount ServiceAccount => account;

        /// <summary>What the host handed this worker, kept so a test can assert the pairing.</summary>
        public QueueWorkerContext? Received { get; private set; }

        public void Register(QueueWorkerContext context) => Received = context;
    }

    private static IHostApplicationBuilder Builder()
    {
        // Development, because what is composed here is registration and a Production host refuses Temporal without
        // a credential before any worker is reached — TemporalConnectionTests asserts that refusal.
        var builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });

        // Registration only: nothing dials Temporal here, and the hosted worker is removed by the same
        // switch the other composition tests use.
        Environment.SetEnvironmentVariable("LEMBOS_SKIP_TEMPORAL_WORKER", "1");

        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:temporal"] = "localhost:7233" });

        return builder;
    }

    // Why: the failure this replaces is silent. Two workers on one queue both poll it, Temporal hands a task
    // to whichever got there first, and the activity runs as that worker's service account — so the identity
    // a write carries is decided by a race and the roles stop bounding anything.
    [TestMethod]
    public void AQueueServedByTwoWorkersIsRefused()
    {
        var workers = new IQueueWorker[]
        {
            new FakeWorker("shared", BuiltInServiceAccounts.DirectorySynchronizer),
            new FakeWorker("shared", BuiltInServiceAccounts.DriftReconciler)
        };

        var identity = Identity(
            BuiltInServiceAccounts.DirectorySynchronizer, BuiltInServiceAccounts.DriftReconciler);

        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => Builder().AddQueueWorkers(workers, Configuration(identity)));

        Assert.Contains("'shared' task queue", exception.Message);
    }

    // Why: without the key the worker obtains no token and every call it makes is refused — reported by
    // the token endpoint as invalid_client, which reads like a wrong key rather than an absent one.
    [TestMethod]
    public void AWorkerWhoseAccountHasNoKeyIsRefused()
    {
        var workers = new IQueueWorker[]
        {
            new FakeWorker("directory-sync", BuiltInServiceAccounts.DirectorySynchronizer)
        };

        // A key for the other account only, which is the shape a half-updated deployment actually has.
        var exception = Assert.ThrowsExactly<InvalidOperationException>(
            () => Builder().AddQueueWorkers(workers, Configuration(Identity(BuiltInServiceAccounts.DriftReconciler))));

        Assert.Contains("Identity:Keys:directory-synchronizer", exception.Message);
    }

    // Why: the point of the separation. Each worker resolves the source for its own account, so a token
    // minted for one is never handed to another — and a single shared source would be indistinguishable
    // from this until the day the two accounts' roles differed.
    [TestMethod]
    public void EachAccountGetsItsOwnTokenSource()
    {
        var builder = Builder();

        var identity = Identity(
            BuiltInServiceAccounts.DirectorySynchronizer, BuiltInServiceAccounts.DriftReconciler);

        builder.AddQueueWorkers(
            [
                new FakeWorker("directory-sync", BuiltInServiceAccounts.DirectorySynchronizer),
                new FakeWorker("execution", BuiltInServiceAccounts.DriftReconciler)
            ],
            Configuration(identity));

        using var services = builder.Services.BuildServiceProvider();

        var synchronizer = services.GetRequiredKeyedService<ServiceAccountTokenSource>(
            BuiltInServiceAccounts.DirectorySynchronizer.ClientId);

        var reconciler = services.GetRequiredKeyedService<ServiceAccountTokenSource>(
            BuiltInServiceAccounts.DriftReconciler.ClientId);

        Assert.AreNotSame(synchronizer, reconciler);

        // Singletons, so the token each caches is actually reused. Registered as a typed client before, the
        // provider was transient and its cache lived only as long as the handler chain it happened to be in.
        Assert.AreSame(
            synchronizer,
            services.GetRequiredKeyedService<ServiceAccountTokenSource>(
                BuiltInServiceAccounts.DirectorySynchronizer.ClientId));
    }

    // Why: two workers may legitimately share an identity, and registering it twice would leave two
    // sources each minting and caching a token for the same account.
    [TestMethod]
    public void ASharedAccountIsRegisteredOnce()
    {
        var builder = Builder();

        builder.AddQueueWorkers(
            [
                new FakeWorker("first", BuiltInServiceAccounts.DriftReconciler),
                new FakeWorker("second", BuiltInServiceAccounts.DriftReconciler)
            ],
            Configuration(Identity(BuiltInServiceAccounts.DriftReconciler)));

        var registrations = builder.Services.Count(descriptor =>
            descriptor.ServiceType == typeof(ServiceAccountTokenSource));

        Assert.AreEqual(1, registrations);
    }

    // Why: a misspelled client id binds perfectly well and then finds no key, so the flow ends at an
    // invalid_client naming an account nobody configured rather than at the entry that was typed wrong.
    [TestMethod]
    public void AKeyForAnUnknownAccountIsReported()
    {
        var identity = new ServiceAccountsConfig
        {
            Url = "https://identity.test",
            Keys = { ["directory-syncronizer"] = TestKey }
        };

        CollectionAssert.Contains(
            identity.Validate().Select(failure => failure.Contains("names no known service account")).ToList(),
            true);
    }

    // Why: a delegation-only account authenticates with client_credentials perfectly well and the token
    // carries no authority at all, so every call would be refused in a way that looks like a missing role.
    // This host acts as the platform; there is no person for it to act on behalf of.
    [TestMethod]
    public void ADelegationOnlyAccountIsRefused()
    {
        var identity = Identity(BuiltInServiceAccounts.AgentRunner);

        CollectionAssert.Contains(
            identity.Validate().Select(failure => failure.Contains("delegation-only")).ToList(),
            true);
    }

    // Why: the host is the only thing that sees every identity. A worker handed the whole configuration
    // could authenticate as any account in it, and the separation the worker seam exists to enforce would
    // be a convention rather than a fact.
    [TestMethod]
    public void EachWorkerIsHandedItsOwnAccountRatherThanEverybodys()
    {
        // Given
        var builder = Builder();
        var sync = new FakeWorker("directory-sync", BuiltInServiceAccounts.DirectorySynchronizer);
        var execution = new FakeWorker("execution-terraform", BuiltInServiceAccounts.ExecutionAgent);

        // When
        builder.AddQueueWorkers(
            [sync, execution],
            Configuration(Identity(
                BuiltInServiceAccounts.DirectorySynchronizer, BuiltInServiceAccounts.ExecutionAgent)));

        // Then — a client registered through the context carries the worker's own authority, and there is
        // no argument through which it could carry another's.
        Assert.IsNotNull(sync.Received);
        Assert.IsNotNull(execution.Received);
        Assert.AreEqual("https://orchestrator.test", execution.Received!.Services.OrchestratorInternal);
    }

    // Why: Interceptors is a whole list. The telemetry's interceptor is added after the others, and an assignment
    // there would have dropped the tracing that makes a failed activity findable and the account every activity
    // runs as — with nothing failing.
    [TestMethod]
    public void EachWorkerReportsScheduledWork_BesideItsTracingAndItsAccount()
    {
        // Given
        var builder = Builder();
        var sync = new FakeWorker("directory-sync", BuiltInServiceAccounts.DirectorySynchronizer);

        // When
        builder.AddQueueWorkers([sync], Configuration(Identity(BuiltInServiceAccounts.DirectorySynchronizer)));

        // Then
        var options = builder.Services.BuildServiceProvider()
            .GetRequiredService<IOptionsMonitor<TemporalWorkerServiceOptions>>()
            .Get(sync.Received!.Worker.ConfigureOptions().Name);

        CollectionAssert.AreEqual(
            new[] { typeof(TracingInterceptor), typeof(ServiceAccountInterceptor), typeof(ScheduledWorkInterceptor) },
            options.Interceptors!.Select(interceptor => interceptor.GetType()).ToArray());
    }
}
