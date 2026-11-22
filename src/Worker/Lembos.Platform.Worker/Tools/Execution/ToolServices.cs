using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Execution.Capacity;
using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Lembos.Platform.Worker.Tools.Execution.Toolchain;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;
using Lembos.Platform.Worker.Tools.Terraform.Infrastructure;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// What every tool's fleet needs, whichever tool it runs: fetching the module or chart, fetching the tool, and room to
/// run it.
/// </summary>
/// <remarks>
/// Registered by each tool's registration, and by the check and inspect steps', rather than assumed from another,
/// because a fleet may host one tool and not the other. <c>TryAdd</c> throughout, so hosting both registers each once.
/// </remarks>
internal static class ToolServices
{
    public static void Register(QueueWorkerContext context)
    {
        var services = context.ServiceCollection;

        // Unauthenticated on purpose: the release hosts these binaries come from — HashiCorp's and helm's — are
        // public CDNs, and sending a service account token to one would leak platform credentials to a third
        // party for no benefit.
        services.AddHttpClient(ToolchainProvisioner.HttpClientName);

        services.TryAddSingleton<ArtifactFetcher>();
        services.TryAddSingleton<OciArtifactFetcher>();

        // Unauthenticated as far as the platform is concerned, like the credential probe's: a registry is somebody
        // else's host and never receives a service-account token.
        services.AddHttpClient(OciArtifactFetcher.HttpClientName);
        services.TryAddScoped<ConnectionObserver>();
        services.TryAddScoped<ArtifactAccess>();
        services.TryAddScoped<ArtifactProbe>();

        // Unauthenticated, for the reason the toolchain client is: the hosts a credential is presented to are
        // somebody else's, and a service-account token sent to one would leak.
        services.AddHttpClient(SourceAccessProbe.HttpClientName);
        services.TryAddScoped<SourceAccessProbe>();
        services.TryAddScoped<IdentityProbe>();
        services.TryAddSingleton(provider => new ToolchainProvisioner(
            provider.GetRequiredService<IHttpClientFactory>().CreateClient(ToolchainProvisioner.HttpClientName),
            provider.GetRequiredService<WorkspaceConfig>(),
            provider.GetRequiredService<ILogger<ToolchainProvisioner>>()));

        // One admission for both tool fleets, so the ceiling is the worker's rather than each tool's (ADR012).
        // The probe reads the container; the clock is here so a test can move it.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IResourceProbe>(provider => new ContainerResources(
            provider.GetRequiredService<WorkspaceConfig>().WorkDirectory,
            provider.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<ToolSlotSupplier>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, WorkspaceJanitor>());

        // A worker shutting down interrupts the tool and gives it its grace period to write its state and let
        // go of its lock (ADR012); the host's own default of thirty seconds ended the process — and the tool
        // with it — long before. The pod's termination grace in the chart allows the same.
        services.AddOptions<HostOptions>()
            .Configure<WorkspaceConfig>((host, workspace) =>
            {
                var window = workspace.CancellationGracePeriod + TimeSpan.FromSeconds(30);

                if (host.ShutdownTimeout < window)
                    host.ShutdownTimeout = window;
            });
    }

    /// <summary>
    /// Preparing a tool's work: each tool's preparer, and the reading that every tool's work shares before a preparer
    /// is asked.
    /// </summary>
    /// <remarks>
    /// Registered by each tool's instance step group work, where its tool runs, and with <c>TryAdd</c>, since each
    /// preparer is wanted once whichever registers it first.
    /// </remarks>
    public static void RegisterPreparation(QueueWorkerContext context)
    {
        var services = context.ServiceCollection;

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IToolPreparer, TerraformPreparer>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IToolPreparer, OpenTofuPreparer>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IToolPreparer, HelmPreparer>());
        services.TryAddScoped<WorkPreparer>();
    }
}
