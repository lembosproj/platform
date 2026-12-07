using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Lembos.ServiceDefaults;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// Streams are counted apart from requests (ADR009): a WebSocket and a stream of server-sent events are left out of
/// the HTTP request metrics and counted as streams instead.
/// </summary>
/// <remarks>Against a real Kestrel, because a WebSocket upgrade needs a real connection.</remarks>
[TestClass]
public class StreamMetricsTests
{
    public TestContext TestContext { get; set; } = null!;

    // Why: a subscription or a circuit stays open for minutes or hours. Counted as one request that took that long, it
    // puts a service's latency at the top bucket, and the requests people wait on can no longer be seen behind it.
    [TestMethod]
    public async Task Streams_AreCountedAsStreams_AndOnlyRequestsAsRequests()
    {
        // Given
        var port = FreePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([new("urls", $"http://127.0.0.1:{port}")]);
        builder.AddServiceDefaults();

        await using var app = builder.Build();
        app.UseWebSockets();
        app.MapGet("/api", () => "served");
        app.MapGet("/events", async (HttpContext context) =>
        {
            context.Response.ContentType = "text/event-stream";
            await context.Response.WriteAsync("data: one\n\n");
        });
        app.Map("/socket", async (HttpContext context) =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
        });

        var requests = new ConcurrentQueue<string>();
        var streams = new ConcurrentQueue<string>();
        var meters = app.Services.GetRequiredService<IMeterFactory>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, subscribed) =>
        {
            if (instrument.Meter.Scope == meters
                && instrument.Name is "http.server.request.duration" or "lembos.http.stream.duration")
                subscribed.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((instrument, _, tags, _) =>
        {
            var named = tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value?.ToString());
            if (instrument.Name == "http.server.request.duration")
                requests.Enqueue(named.GetValueOrDefault("http.route") ?? "(no route)");
            else
                streams.Enqueue($"{named["lembos.stream.type"]} {named["http.route"]}");
        });
        listener.Start();

        await app.StartAsync(TestContext.CancellationToken);

        // When
        using var client = new HttpClient();
        await client.GetStringAsync($"http://127.0.0.1:{port}/api", TestContext.CancellationToken);
        await client.GetStringAsync($"http://127.0.0.1:{port}/events", TestContext.CancellationToken);

        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/socket"), TestContext.CancellationToken);
        await socket.ReceiveAsync(new byte[16], TestContext.CancellationToken);

        await app.StopAsync(TestContext.CancellationToken);

        // Then
        Assert.AreSequenceEqual(["/api"], requests.ToList());
        CollectionAssert.AreEquivalent(new[] { "server_sent_events /events", "websocket /socket" }, streams.ToList());
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
