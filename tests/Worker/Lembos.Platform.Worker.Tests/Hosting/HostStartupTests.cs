using Lembos.Core.Authorization;
using Lembos.Identity.Client;
using Lembos.Platform.Worker.Workflows.DirectorySync.Hosting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Lembos.Platform.Worker.Tests.Hosting;

/// <summary>
/// That the host composes, and that its workers end up holding what they declared.
/// </summary>
/// <remarks>
/// The cheap half of "does this run". Composition is where this host's mistakes are: the workers are
/// assembled from a list, each brings a task queue and a service account, and everything they register is
/// resolved from a container built at startup. A worker that named an account nobody supplied a key for,
/// or a scheduler that could not be constructed, fails here — in a second, without Postgres, Identity or
/// Temporal, which is the point.
/// <para>
/// Nothing dials Temporal. The worker is removed by <c>LEMBOS_SKIP_TEMPORAL_WORKER</c>, the client connects
/// lazily and no workflow is started, and the sync schedule is not created because the default user
/// management mode is self-managed — which the scheduler checks first, and refuses on, before it reaches
/// for the client.
/// </para>
/// </remarks>
[TestClass]
public sealed class HostStartupTests
{
    // Why: the whole composition, exercised. Every registration this host makes is resolved when the
    // container is built, so a worker wired against something absent cannot reach a deployment.
    [TestMethod]
    public void TheHostStartsAndComposesItsWorkers()
    {
        using var factory = new PlatformWorkerFactory();

        Assert.IsNotNull(factory.Services.GetRequiredService<IHostEnvironment>());
    }

    // Why: the identity separation, at the level that actually matters — the host really did register the
    // account its one worker declared, under the client id Identity registers it as.
    [TestMethod]
    public void TheDirectorySyncWorkersAccountIsRegistered()
    {
        using var factory = new PlatformWorkerFactory();

        var source = factory.Services.GetRequiredKeyedService<ServiceAccountTokenSource>(
            BuiltInServiceAccounts.DirectorySynchronizer.ClientId);

        Assert.IsNotNull(source);
    }

    // Why: the scheduler is constructed with its worker's queue rather than resolving it from configuration,
    // so nothing but composition proves it can be constructed at all.
    [TestMethod]
    public void TheSyncSchedulerIsHosted()
    {
        using var factory = new PlatformWorkerFactory();

        var hosted = factory.Services.GetServices<IHostedService>();

        Assert.Contains(service => service is DirectorySyncScheduler, hosted);
    }
}

internal sealed class PlatformWorkerFactory : WebApplicationFactory<Program>
{
    static PlatformWorkerFactory()
    {
        // The worker itself is registered but never started: it dials Temporal when the host starts, which
        // is right in a deployment and wrong for a test that only asserts the host composes.
        Environment.SetEnvironmentVariable("LEMBOS_SKIP_TEMPORAL_WORKER", "1");

        // The environment rather than ConfigureAppConfiguration, because Program.cs reads
        // builder.Configuration while the builder is still being composed — before the factory's
        // configuration callbacks are applied. The app host supplies both in a deployment.
        Environment.SetEnvironmentVariable("ConnectionStrings__temporal", "localhost:7233");

        // One per worker, because the host refuses to compose a worker whose account has no key — a
        // worker that could obtain no token would poll a queue and fail every call it made.
        var key = System.Security.Cryptography.RSA.Create(2048).ExportPkcs8PrivateKeyPem();

        Environment.SetEnvironmentVariable(
            $"Identity__Keys__{BuiltInServiceAccounts.DirectorySynchronizer.ClientId}", key);

        Environment.SetEnvironmentVariable(
            $"Identity__Keys__{BuiltInServiceAccounts.ExecutionAgent.ClientId}", key);

        Environment.SetEnvironmentVariable(
            $"Identity__Keys__{BuiltInServiceAccounts.Notifier.ClientId}", key);

        Environment.SetEnvironmentVariable(
            $"Identity__Keys__{BuiltInServiceAccounts.DriftReconciler.ClientId}", key);

        // Service discovery, exactly as the app host injects it for every WithReference. Present here
        // because their absence is what let this host bind its own settings over the section service
        // discovery owns: the worker composed perfectly in a test and refused to start under the app host,
        // reporting an unknown property named after a resource nobody had configured.
        Environment.SetEnvironmentVariable("services__identity__https__0", "https://localhost:17001");
        Environment.SetEnvironmentVariable("services__orchestrator__https__0", "https://localhost:17002");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment("Development");
}
