using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Lembos.ServiceDefaults;

/// <summary>
/// The certificate the HTTPS listeners present, read again whenever its file changes.
/// </summary>
/// <remarks>
/// A mounted Secret is replaced in place when cert-manager renews it or the setup job reissues it. If the file
/// were read only once, the old certificate would be served until somebody restarted every pod, and nobody would
/// notice until the day it expired. One timestamp check per handshake avoids that.
/// </remarks>
internal sealed class ListenerCertificate(ListenersConfig config)
{
    private readonly Lock _gate = new();
    private X509Certificate2? _current;
    private DateTime _loadedFrom;

    public X509Certificate2 Current()
    {
        var written = File.GetLastWriteTimeUtc(config.CertificatePath!);

        lock (_gate)
        {
            if (_current is null || written != _loadedFrom)
            {
                _current = config.Load();
                _loadedFrom = written;
            }

            return _current;
        }
    }
}

/// <summary>
/// Serves the health endpoints on the management port, and nothing else there.
/// </summary>
/// <remarks>
/// A startup filter rather than a branch in <c>MapDefaultEndpoints</c>, so it runs ahead of all the middleware a
/// host places itself. Otherwise Identity's HTTPS redirection would send the kubelet's plain probe to the public
/// listener, where the endpoints deliberately do not exist. The other direction matters as much. The management
/// port is plain HTTP, so GraphQL or a token endpoint answering on it would be the unencrypted hop that the rest
/// of ADR009 removes.
/// </remarks>
internal sealed class ManagementPortStartupFilter(int port) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            app.UseWhen(context => context.Connection.LocalPort == port, management =>
            {
                // The kubelet's probes are not requests anybody made: counted, they are every request a service with
                // no other traffic shows, and they dilute the error rate and latency of the rest.
                management.Use((context, nextInBranch) =>
                {
                    if (context.Features.Get<IHttpMetricsTagsFeature>() is { } metrics)
                        metrics.MetricsDisabled = true;

                    return nextInBranch(context);
                });
                management.UseHealthChecks(HostingExtensions.HealthEndpointPath);
                management.UseHealthChecks(HostingExtensions.AlivenessEndpointPath, HostingExtensions.LivenessOnly);
                management.Run(context =>
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return Task.CompletedTask;
                });
            });

            next(app);
        };
}

/// <summary>
/// Refuses to finish starting when a listener other than the management port speaks plain HTTP, outside
/// Development and without a mesh to encrypt it.
/// </summary>
/// <remarks>
/// Checked against the addresses the server actually bound, once it has bound them, rather than against the
/// settings that might have produced them. A listener can come from <c>ASPNETCORE_URLS</c>,
/// <c>ASPNETCORE_HTTP_PORTS</c>, a <c>Kestrel:Endpoints</c> section or a default. Reasoning about all of those
/// is how a plain one gets missed, and the bound address is a fact.
/// </remarks>
internal sealed class PlainListenerGuard(
    IServiceProvider services,
    IHostEnvironment environment,
    ListenersConfig listeners,
    HealthChecksConfig health) : IHostedLifecycleService
{
    public Task StartedAsync(CancellationToken cancellationToken)
    {
        if (environment.IsDevelopment() || listeners.EncryptedByMesh)
            return Task.CompletedTask;

        var addresses = services.GetService<IServer>()?.Features.Get<IServerAddressesFeature>()?.Addresses ?? [];
        var plain = PlainListeners(addresses, health.Port);

        if (plain.Count > 0)
        {
            throw new InvalidOperationException(
                $"This service listens in plain HTTP on {string.Join(", ", plain)}, outside Development. Every "
                + "request it answers carries a token, a cookie or a client secret. Serve HTTPS with "
                + $"{ListenersConfig.SectionName}:{nameof(ListenersConfig.CertificatePath)} and "
                + $"{nameof(ListenersConfig.PrivateKeyPath)} (and ASPNETCORE_HTTPS_PORTS), or set "
                + $"{ListenersConfig.SectionName}:{nameof(ListenersConfig.EncryptedByMesh)} where a service mesh "
                + $"encrypts every hop to this pod. Only {HealthChecksConfig.SectionName}:{nameof(HealthChecksConfig.Port)}, "
                + "which answers nothing but the health endpoints, may stay plain.");
        }

        return Task.CompletedTask;
    }

    /// <summary>The bound addresses that are plain HTTP and are not the management port.</summary>
    internal static IReadOnlyList<string> PlainListeners(IEnumerable<string> addresses, int? managementPort) =>
    [
        .. addresses.Where(address =>
            BindingAddress.Parse(address) is { Scheme: "http" } binding && binding.Port != managementPort)
    ];

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
