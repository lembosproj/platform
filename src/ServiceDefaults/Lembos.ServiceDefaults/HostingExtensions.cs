using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Lembos.ServiceDefaults;

/// <summary>
/// Telemetry, health, service discovery and resilience — the defaults every Lembos service takes.
/// </summary>
public static class HostingExtensions
{
    private const string HealthCheckName = "self";
    private const string LivenessTag = "live";
    internal const string HealthEndpointPath = "/health";
    internal const string AlivenessEndpointPath = "/alive";

    internal static HealthCheckOptions LivenessOnly { get; } =
        new() { Predicate = registration => registration.Tags.Contains(LivenessTag) };

    extension(IHostApplicationBuilder builder)
    {
        /// <param name="activitySources">
        /// Names of the service's own <c>ActivitySource</c>s. The caller passes them in, and this method does not
        /// discover them. A source that nobody subscribes to produces null activities and records nothing, with
        /// no warning. So the list of what a service traces is stated at composition, where a reviewer can see it.
        /// </param>
        public IHostApplicationBuilder AddServiceDefaults(params string[] activitySources)
        {
            builder.ConfigureOpenTelemetry(activitySources);

            builder.Services.AddHealthChecks()
                // A liveness check that only proves the process is answering. Readiness is whatever a service
                // adds on top — for one with a database, that its migrations have run.
                .AddCheck(HealthCheckName, () => HealthCheckResult.Healthy(), [LivenessTag]);

            // Bound here, so every host that takes the defaults also takes this one and no caller has to
            // remember it. Optional: the type's own default is a working configuration.
            var health = builder.Services.AddValidatedConfig<HealthChecksConfig>(
                builder.Configuration, HealthChecksConfig.SectionName, required: false);

            if (health.Port is { } managementPort)
                builder.Services.AddTransient<IStartupFilter>(_ => new ManagementPortStartupFilter(managementPort));

            builder.Services.AddTransient<IStartupFilter, StreamMetricsStartupFilter>();

            builder.AddListenerSecurity();

            builder.Services.AddServiceDiscovery();

            builder.Services.ConfigureHttpClientDefaults(http =>
            {
                http.AddStandardResilienceHandler();
                http.AddServiceDiscovery();
            });

            return builder;
        }

        /// <summary>
        /// HTTPS from the configured certificate on every TLS listener, and the guard that refuses a plain one
        /// (see <see cref="ListenersConfig"/>).
        /// </summary>
        /// <remarks>
        /// It uses <c>ConfigureHttpsDefaults</c>, so it reaches every HTTPS endpoint however that endpoint was
        /// declared: <c>ASPNETCORE_HTTPS_PORTS</c> in the chart, or an endpoint in configuration. Naming endpoints
        /// here would reach only the ones this method knew about.
        /// </remarks>
        private void AddListenerSecurity()
        {
            var listeners = builder.Services.AddValidatedConfig<ListenersConfig>(
                builder.Configuration, ListenersConfig.SectionName, required: false);

            if (listeners.HasCertificate)
            {
                var certificate = new ListenerCertificate(listeners);

                builder.Services.Configure<KestrelServerOptions>(kestrel =>
                    kestrel.ConfigureHttpsDefaults(https =>
                        https.ServerCertificateSelector = (_, _) => certificate.Current()));
            }

            builder.Services.AddHostedService<PlainListenerGuard>();
        }

        private void ConfigureOpenTelemetry(string[] activitySources)
        {
            builder.Logging.AddOpenTelemetry(logging =>
            {
                logging.IncludeFormattedMessage = true;
                logging.IncludeScopes = true;
            });

            builder.Services.AddOpenTelemetry()
                .WithMetrics(metrics => metrics
                    .AddMeter(StreamMetricsStartupFilter.MeterName)
                    .AddAspNetCoreInstrumentation()
                    .AddRuntimeInstrumentation()
                    .AddHttpClientInstrumentation())
                .WithTracing(tracing =>
                {
                    // Everything, in development: a sampled trace is worse than no trace when the thing being
                    // debugged is the one request that failed.
                    if (builder.Environment.IsDevelopment())
                        tracing.SetSampler(new AlwaysOnSampler());

                    tracing.AddSource(builder.Environment.ApplicationName);

                    foreach (var source in activitySources)
                        tracing.AddSource(source);

                    tracing
                        .AddAspNetCoreInstrumentation(options =>
                            // Health probes run continuously and say nothing about a request anybody made.
                            options.Filter = context =>
                                !context.Request.Path.StartsWithSegments(HealthEndpointPath)
                                && !context.Request.Path.StartsWithSegments(AlivenessEndpointPath))
                        .AddHttpClientInstrumentation();
                });

            builder.AddOpenTelemetryExporters();
        }

        /// <summary>
        /// Trusts the forwarded headers a reverse proxy sets, from the sources <see cref="ForwardedHeadersConfig"/>
        /// names, and applies them before anything else runs.
        /// </summary>
        /// <remarks>
        /// The trusted sources come from configuration. Trusting every address is wrong even though the proxy's
        /// address is not known at build time, because it is known at deployment time. A cluster network is not a
        /// trust boundary. Every pod on it reaches these listeners, and a pod that wrote its own
        /// <c>X-Forwarded-For</c> would be rate-limited as somebody else.
        /// <para>
        /// Development keeps the framework's default, the loopback address, which is where the app host's
        /// gateway connects from. Outside Development the section must name a source, and a host refuses to start
        /// until it does. With the default, the ingress's headers would be ignored and every <c>/connect</c>
        /// request refused as plain HTTP. That looks like a broken grant rather than the missing setting it is.
        /// </para>
        /// <para>
        /// A startup filter places the middleware, not a call in <c>Program.cs</c>. A call there is never first
        /// in the pipeline, however early it is written. Startup filters run ahead of all of it, and OpenIddict
        /// registers its server middleware as one. See <see cref="ForwardedHeadersStartupFilter"/> for what goes
        /// wrong otherwise.
        /// </para>
        /// </remarks>
        public void AddHeadersForwarding()
        {
            var config = builder.Services.AddValidatedConfig<ForwardedHeadersConfig>(
                builder.Configuration, ForwardedHeadersConfig.SectionName, required: false);

            if (!config.IsConfigured && !builder.Environment.IsDevelopment())
            {
                throw new InvalidOperationException(
                    $"{ForwardedHeadersConfig.SectionName} names no source to take forwarded headers from, and "
                    + "outside Development the default — the loopback address — is not where a proxy connects "
                    + $"from. Set {ForwardedHeadersConfig.SectionName}:KnownNetworks to the networks the ingress "
                    + $"controller runs in (CIDR notation), {ForwardedHeadersConfig.SectionName}:KnownProxies to "
                    + $"its addresses, or {ForwardedHeadersConfig.SectionName}:TrustAnySource to true where the "
                    + "network already admits nothing but the proxy to this listener.");
            }

            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders =
                    ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;

                if (config.TrustAnySource)
                {
                    options.KnownIPNetworks.Clear();
                    options.KnownProxies.Clear();
                    return;
                }

                // Added beside the loopback default, not in place of it: the app host's gateway and a sidecar
                // proxy both connect from there, and a deployment naming its ingress's network has not asked
                // for the loopback to stop being one.
                foreach (var network in config.KnownNetworks)
                    options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));

                foreach (var proxy in config.KnownProxies)
                    options.KnownProxies.Add(IPAddress.Parse(proxy));
            });

            // Index 0, so this is the first IStartupFilter registered and therefore the outermost — the
            // filters are applied in reverse, so first registered is first to run.
            builder.Services.Insert(0, ServiceDescriptor.Transient<IStartupFilter, ForwardedHeadersStartupFilter>());
        }

        private void AddOpenTelemetryExporters()
        {
            // Configured by the orchestrator that launched the process. Absent means nothing is listening, and
            // exporting to nowhere is a per-request cost for no signal.
            if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
                builder.Services.AddOpenTelemetry().UseOtlpExporter();
        }
    }

    extension(IServiceCollection services)
    {
        /// <summary>
        /// The default CORS policy: the origins named, and nothing else.
        /// </summary>
        /// <remarks>
        /// An absent or empty value means <b>no</b> cross-origin access. If it meant <c>AllowAnyOrigin</c>,
        /// "nobody configured this" and "anybody may call this" would be the same state. The impact would be
        /// limited, because these APIs authenticate by bearer token and a wildcard policy cannot carry
        /// credentials. But it is the wrong direction for a default to fail in.
        /// <para>
        /// A wildcard is still possible, written as <c>*</c>. Written out, it is a decision somebody made and a
        /// string somebody can search for, not the result of an unset key.
        /// </para>
        /// </remarks>
        public void AddDefaultCors(string? allowedOrigins) =>
            services.AddCors(options => options.AddDefaultPolicy(policy =>
            {
                if (allowedOrigins?.Trim() == "*")
                {
                    // No credentials with a wildcard origin — the browser refuses the combination, and asking
                    // for it produces a CORS failure that reads like a server error.
                    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod();
                    return;
                }

                // Trimmed as well as split. Without TrimEntries a value of nothing but spaces splits into a
                // single whitespace "origin" that matches no request and reads, in a dump of the policy, like
                // a configured one — and "a; ;b" quietly becomes three.
                var origins = allowedOrigins?.Split(
                        ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    ?? [];

                // WithOrigins over an empty set matches nothing, so no Access-Control-Allow-Origin is written
                // and the browser refuses the call. That is the intended outcome, not a degenerate one.
                policy.WithOrigins(origins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials();
            }));
    }

    extension(WebApplication app)
    {
        /// <summary>
        /// Health endpoints: on in development, and elsewhere only when the deployment asks for them.
        /// </summary>
        /// <remarks>
        /// Exposing these publicly advertises internal dependency state, so they are not on by default outside
        /// development. The opt-in is <see cref="HealthChecksConfig.Enabled"/>.
        /// <para>
        /// The opt-in matters because every host calls this method. Without it, no non-development deployment
        /// would have a liveness or readiness endpoint. An orchestrator needs those to restart a stuck pod, or to
        /// hold traffic off a pod that has not finished migrating. The Helm chart also has to point its probes at
        /// something.
        /// </para>
        /// <para>
        /// Where the endpoints should not be reachable from outside, the answer is a separate listener, not a
        /// missing route. <c>AdminEndpoints</c> makes the same split by binding its surface to a management port,
        /// and <see cref="HealthChecksConfig.Port"/> makes it for these.
        /// </para>
        /// </remarks>
        public WebApplication MapDefaultEndpoints()
        {
            var configured = app.Services.GetRequiredService<HealthChecksConfig>();

            // With a management port the endpoints live there alone, served ahead of the pipeline by
            // ManagementPortStartupFilter; mapping them here as well would put them back on the public listener.
            if (configured.Port is not null || !configured.IsServed(app.Environment.IsDevelopment()))
                return app;

            // Left out of the HTTP metrics, as the management port leaves them out, and as tracing does.
            app.MapHealthChecks(HealthEndpointPath).DisableHttpMetrics();
            app.MapHealthChecks(AlivenessEndpointPath, LivenessOnly).DisableHttpMetrics();

            return app;
        }
    }
}
