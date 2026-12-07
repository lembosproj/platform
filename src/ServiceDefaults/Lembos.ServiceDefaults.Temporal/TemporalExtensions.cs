using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Temporalio.Client;
using Temporalio.Extensions.DiagnosticSource;
using Temporalio.Extensions.Hosting;
using Temporalio.Extensions.OpenTelemetry;
using Temporalio.Runtime;
using Temporalio.Worker.Interceptors;

namespace Lembos.ServiceDefaults.Temporal;

/// <summary>Durable execution: a Temporal client, and a Worker serving one task queue.</summary>
/// <remarks>
/// Both wire the SDK's <see cref="TracingInterceptor"/>. That is the reason this code is here rather than each host
/// calling <c>AddTemporalClient</c> directly. Without the interceptor a workflow is a gap in the trace: the request
/// that started it ends at the client call, the activity that ran on the other service begins a trace of its own, and
/// nothing joins them. With it, the span context travels in the workflow's headers. So "invite a user" is one trace
/// from the Portal through the Orchestrator, across Temporal, into Identity. Only that view answers what actually
/// happened to a sync.
/// </remarks>
public static class TemporalExtensions
{
    /// <summary>The connection the app host injects; see <c>AddTemporal</c> in the app host.</summary>
    public const string ConnectionName = "temporal";

    /// <summary>
    /// Set to <c>1</c> or <c>true</c> to compose the worker's dependencies without running it. It is for hosts that a
    /// test starts without a Temporal server. Never set it in a deployment: there a host that cannot reach Temporal
    /// should fail loudly rather than serve traffic while its syncs quietly do not run.
    /// </summary>
    private const string SkipWorkerVariable = "LEMBOS_SKIP_TEMPORAL_WORKER";

    /// <summary>
    /// The sources the SDK's tracing interceptor publishes on. Passed to <c>AddServiceDefaults</c> so that they are
    /// subscribed to. A source that nobody subscribes to records nothing, and nothing reports it (ADR009).
    /// </summary>
    public static string[] ActivitySources =>
    [
        TracingInterceptor.ClientSource.Name,
        TracingInterceptor.WorkflowsSource.Name,
        TracingInterceptor.ActivitiesSource.Name
    ];

    /// <summary>The meter the SDK's own metrics are recorded on: task slots, polls, activity and workflow outcomes.</summary>
    public const string MeterName = "Temporalio";

    /// <summary>
    /// One runtime for the process, which every client and worker in it shares, with the SDK's metrics on
    /// <see cref="MeterName"/>.
    /// </summary>
    /// <remarks>
    /// Without it the SDK records its metrics nowhere, and how busy a worker is, or how long work waits before it
    /// starts, cannot be seen. A runtime is costly and meant to be shared, so there is only one. Durations are in
    /// seconds, as every other duration the services report is.
    /// </remarks>
    private static readonly Lazy<TemporalRuntime> Runtime = new(() => new TemporalRuntime(new TemporalRuntimeOptions
    {
        Telemetry = new TelemetryOptions
        {
            Metrics = new MetricsOptions
            {
                // The SDK would label every series service_name="temporal-core-sdk", which hides the service's own name,
                // the one each dashboard selects on.
                AttachServiceName = false,
                CustomMetricMeter = new CustomMetricMeter(new Meter(MeterName)),
                CustomMetricMeterOptions = new CustomMetricMeterOptions
                {
                    HistogramDurationFormat = CustomMetricMeterOptions.DurationFormat.FloatSeconds
                }
            }
        }
    }));

    extension(IHostApplicationBuilder builder)
    {
        /// <summary>
        /// Registers a Temporal client for starting workflows.
        /// </summary>
        public IHostApplicationBuilder AddTemporalClient(Action<TemporalClientOptions>? configure = null)
        {
            var target = builder.Configuration.GetConnectionString(ConnectionName)
                ?? throw new InvalidOperationException(
                    $"No '{ConnectionName}' connection string is configured. The app host supplies it by "
                    + "referencing the Temporal resource; a host started without one cannot start workflows.");

            var options = new TemporalClientOptions();
            configure?.Invoke(options);

            var connection = builder.AddValidatedConfig<TemporalConfig>(TemporalConfig.SectionName, required: false);

            if (!builder.Environment.IsDevelopment() && connection.RefusalOutsideDevelopment() is { } refusal)
                throw new InvalidOperationException(refusal);

            builder.Services.AddTemporalClient(clientOptions =>
            {
                clientOptions.TargetHost = target;
                clientOptions.Namespace = options.Namespace;
                clientOptions.Interceptors = [new TracingInterceptor()];
                clientOptions.DataConverter = TemporalPayloads.DataConverter;
                clientOptions.Runtime = Runtime.Value;
                connection.ApplyTo(clientOptions);
            });

            builder.SubscribeTemporalTracing();

            return builder;
        }

        /// <summary>
        /// Registers the client plus a hosted worker serving one task queue.
        /// </summary>
        /// <remarks>
        /// One queue per call, and a host may call it more than once. The platform Worker does, once for each
        /// workflow family it serves. Deliberately not a single worker registered for several queues: the service
        /// account is chosen per queue. One worker for all of them would mean one identity for every family in the
        /// process, and the roles in <c>BuiltInServiceAccounts</c> would no longer limit anything.
        /// </remarks>
        /// <param name="taskQueue">
        /// The queue this worker serves. Named for the work the worker does rather than for the service whose data it
        /// changes. A worker runs outside the services and writes through their internal APIs (ADR007, ADR009), so it
        /// holds no database to be named after.
        /// </param>
        /// <param name="configure">Changes the client's settings (<see cref="TemporalClientOptions"/>).</param>
        /// <param name="interceptors">
        /// Applied alongside tracing rather than instead of it. Passed in rather than configured by the caller
        /// afterwards, because <c>Interceptors</c> is a whole list: a second assignment replaces the first. The one
        /// that would quietly disappear is the tracing, which is what lets someone find a failed activity.
        /// </param>
        public ITemporalWorkerServiceOptionsBuilder AddTemporalWorker(
            string taskQueue,
            Action<TemporalClientOptions>? configure = null,
            params IWorkerInterceptor[] interceptors)
        {
            builder.AddTemporalClient(configure);

            var registeredBefore = builder.Services.Count;

            var worker = builder.Services
                .AddHostedTemporalWorker(taskQueue)
                .ConfigureOptions(options =>
                    options.Interceptors = [new TracingInterceptor(), .. interceptors]);

            // The worker dials Temporal when the host starts, not lazily on first use, so a host composed
            // without a Temporal server to reach fails to start at all. That is right in production and wrong
            // for a test that only asserts the host composes and routes — the same reason
            // LEMBOS_SKIP_MIGRATIONS exists, and skipped the same way.
            //
            // Only the descriptors this call added are considered, and only the hosted service among them:
            // the client, the options and the interceptor stay registered, so what a test composes is still
            // what production composes apart from the background service it cannot run.
            if (ShouldSkipWorker())
            {
                for (var index = builder.Services.Count - 1; index >= registeredBefore; index--)
                {
                    if (builder.Services[index].ServiceType == typeof(IHostedService))
                        builder.Services.RemoveAt(index);
                }
            }
            else
            {
                builder.WaitForTemporal();
            }

            return worker;
        }

        /// <summary>
        /// Holds the host's start until Temporal answers (<see cref="TemporalReachability"/>). Once per host, however many
        /// queues it serves.
        /// </summary>
        private void WaitForTemporal()
        {
            var target = builder.Configuration.GetConnectionString(ConnectionName) ?? "(no connection string)";

            builder.Services.TryAddSingleton(provider => new TemporalReachability(
                async token =>
                {
                    var client = provider.GetRequiredService<ITemporalClient>();
                    if (!await client.Connection.CheckHealthAsync(options: new RpcOptions { CancellationToken = token }))
                        throw new InvalidOperationException("Temporal answered, but says it is not serving.");
                },
                target,
                provider.GetRequiredService<ILogger<TemporalReachability>>(),
                TemporalReachability.Patience,
                Task.Delay));

            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, TemporalReachability>(
                provider => provider.GetRequiredService<TemporalReachability>()));
        }

        /// <summary>
        /// Adds the SDK's activity sources to the tracer and its meter to the metrics, so workflow and activity spans
        /// and the SDK's metrics reach the same collector as everything else. Idempotent, so it is safe to call both
        /// the client and the worker helpers.
        /// </summary>
        private void SubscribeTemporalTracing() =>
            builder.Services.AddOpenTelemetry()
                .WithTracing(tracing => tracing.AddSource(ActivitySources))
                .WithMetrics(metrics => metrics.AddMeter(MeterName));
    }

    /// <summary>
    /// True when this host was told to compose its Temporal dependencies without using them.
    /// </summary>
    /// <remarks>
    /// Exposed because the worker is not the only thing that connects to Temporal. A scheduler that creates its
    /// schedule does so while the host starts, which fails a startup test the same way a worker would.
    /// </remarks>
    public static bool IsTemporalWorkDisabled => ShouldSkipWorker();

    private static bool ShouldSkipWorker()
    {
        var value = Environment.GetEnvironmentVariable(SkipWorkerVariable);

        return !string.IsNullOrWhiteSpace(value)
            && (value is "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Settings a host may change. The address itself always comes from the app host.</summary>
public sealed class TemporalClientOptions
{
    /// <summary>
    /// Defaults to Temporal's own <c>default</c> namespace, which <c>auto-setup</c> registers on first run.
    /// </summary>
    public string Namespace { get; set; } = "default";
}
