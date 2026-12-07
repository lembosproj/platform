using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;

namespace Lembos.ServiceDefaults;

/// <summary>
/// Counts streams apart from requests: WebSockets, and responses sent as server-sent events. They are left out of the
/// HTTP request metrics and counted on <see cref="MeterName"/> instead.
/// </summary>
/// <remarks>
/// A stream is open for as long as its reader is, and the request metric counts it as one request that took that long.
/// The Portal's circuit is a WebSocket for as long as a tab is open, and a GraphQL subscription is a stream of events
/// for as long as a page watches. Counted as requests, they put a service's latency at the top bucket and say nothing
/// about the requests people wait on. Counted apart, they say how many are open and how long they last. See ADR009.
/// <para>
/// A filter, so it covers every request whichever middleware a host places. Whether a response is a stream of events
/// is known only once it starts, by its content type, so that check waits for the response to start.
/// </para>
/// </remarks>
internal sealed class StreamMetricsStartupFilter : IStartupFilter
{
    public const string MeterName = "Lembos.Http";

    private const string WebSocket = "websocket";
    private const string ServerSentEvents = "server_sent_events";

    private readonly UpDownCounter<long> _active;
    private readonly Histogram<double> _duration;

    public StreamMetricsStartupFilter(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);

        _active = meter.CreateUpDownCounter<long>(
            "lembos.http.streams.active",
            unit: "{stream}",
            description: "Streams open now: WebSockets and server-sent event responses, by type.");

        _duration = meter.CreateHistogram<double>(
            "lembos.http.stream.duration",
            unit: "s",
            description: "How long a stream stayed open, by type and route.",
            advice: new InstrumentAdvice<double>
            {
                // From a page left at once to a tab open all day.
                HistogramBucketBoundaries = [1, 10, 30, 60, 300, 900, 1800, 3600, 7200, 14400, 28800, 86400]
            });
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
        app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (IsWebSocket(context))
                {
                    Opened(context, WebSocket);
                }
                else
                {
                    context.Response.OnStarting(() =>
                    {
                        if (context.Response.ContentType?.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) == true)
                            Opened(context, ServerSentEvents);

                        return Task.CompletedTask;
                    });
                }

                return nextMiddleware(context);
            });

            next(app);
        };

    private void Opened(HttpContext context, string type)
    {
        if (context.Features.Get<IHttpMetricsTagsFeature>() is { } metrics)
            metrics.MetricsDisabled = true;

        var opened = Stopwatch.GetTimestamp();
        var typeTag = new KeyValuePair<string, object?>("lembos.stream.type", type);
        _active.Add(1, typeTag);

        context.Response.OnCompleted(() =>
        {
            _active.Add(-1, typeTag);
            _duration.Record(
                Stopwatch.GetElapsedTime(opened).TotalSeconds,
                typeTag,
                new KeyValuePair<string, object?>(
                    "http.route", (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched"));

            return Task.CompletedTask;
        });
    }

    /// <summary>An upgrade to a WebSocket, over HTTP/1.1, or an extended CONNECT for one, over HTTP/2.</summary>
    private static bool IsWebSocket(HttpContext context) =>
        context.Features.Get<IHttpExtendedConnectFeature>() is { IsExtendedConnect: true, Protocol: var protocol }
            && string.Equals(protocol, WebSocket, StringComparison.OrdinalIgnoreCase)
        || context.Features.Get<IHttpUpgradeFeature>() is { IsUpgradableRequest: true }
            && context.Request.Headers.Upgrade.Any(value =>
                string.Equals(value, WebSocket, StringComparison.OrdinalIgnoreCase));
}
