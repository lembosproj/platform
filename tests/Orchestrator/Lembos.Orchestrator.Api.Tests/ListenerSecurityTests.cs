using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Lembos.ServiceDefaults;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// What a service's listeners answer, and when a service refuses to listen at all (ADR009).
/// </summary>
/// <remarks>
/// Against a real Kestrel on free ports rather than a test server, because both rules are about the socket a
/// request arrived on — which port, and whether it was encrypted — and a test server has neither.
/// </remarks>
[TestClass]
public class ListenerSecurityTests
{
    public TestContext TestContext { get; set; } = null!;

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static WebApplication Service(string environment, string urls, params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });

        builder.Configuration.AddInMemoryCollection(
            settings.Append(("urls", urls)).ToDictionary(entry => entry.Item1, string? (entry) => entry.Item2));

        builder.AddServiceDefaults();

        var app = builder.Build();
        app.MapDefaultEndpoints();
        app.MapGet("/api", () => "served");

        return app;
    }

    private (string CertificatePath, string KeyPath) CertificateFiles()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());

        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        var directory = Directory.CreateTempSubdirectory("lembos-listener-").FullName;
        var certificatePath = Path.Combine(directory, "tls.crt");
        var keyPath = Path.Combine(directory, "tls.key");

        File.WriteAllText(certificatePath, certificate.ExportCertificatePem());
        File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());

        return (certificatePath, keyPath);
    }

    // Why: every request a service answers carries a token, a cookie or a client secret. A deployment that
    // left a listener plain would carry them in clear across a network anything in the cluster can read.
    [TestMethod]
    public async Task OutsideDevelopment_APlainListener_StopsTheServiceStarting()
    {
        // Given
        await using var app = Service(Environments.Production, $"http://127.0.0.1:{FreePort()}");

        // When
        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            app.StartAsync(TestContext.CancellationToken));

        // Then
        Assert.Contains("Listeners:CertificatePath", refused.Message);
        Assert.Contains("Listeners:EncryptedByMesh", refused.Message);
    }

    // Why: a mesh encrypts the hop outside the process, where the service cannot see it. Saying so is a
    // decision the deployment makes; without the statement a meshed service would be refused for nothing.
    [TestMethod]
    public async Task OutsideDevelopment_AStatedMesh_LetsAPlainListenerStart()
    {
        await using var app = Service(Environments.Production, $"http://127.0.0.1:{FreePort()}",
            ("Listeners:EncryptedByMesh", "true"));

        await app.StartAsync(TestContext.CancellationToken);
        await app.StopAsync(TestContext.CancellationToken);
    }

    // Why: the chart's certificate is what makes the listener HTTPS at all. If it did not reach Kestrel the
    // service would have no certificate to present, and every probe and caller would fail the handshake.
    [TestMethod]
    public async Task TheConfiguredCertificate_IsWhatHttpsListenersPresent()
    {
        // Given
        var (certificatePath, keyPath) = CertificateFiles();
        var port = FreePort();
        await using var app = Service(Environments.Production, $"https://127.0.0.1:{port}",
            ("Listeners:CertificatePath", certificatePath),
            ("Listeners:PrivateKeyPath", keyPath));

        await app.StartAsync(TestContext.CancellationToken);

        X509Certificate2? presented = null;
        using var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
            {
                presented = certificate is null ? null : X509CertificateLoader.LoadCertificate(certificate.RawData);
                return true;
            }
        };
        using var client = new HttpClient(handler);

        // When
        var answer = await client.GetStringAsync($"https://127.0.0.1:{port}/api", TestContext.CancellationToken);

        // Then
        Assert.AreEqual("served", answer);
        Assert.IsNotNull(presented);
        using var configured = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(certificatePath, TestContext.CancellationToken));
        Assert.AreEqual(configured.Thumbprint, presented.Thumbprint);

        await app.StopAsync(TestContext.CancellationToken);
    }

    // Why: /health names each dependency's state. Served on the public listener, anybody who can reach the
    // ingress reads which database is down; served nowhere, the kubelet has nothing to probe.
    [TestMethod]
    public async Task WithAManagementPort_HealthIsServedThereAndOnlyThere_AndNothingElseIs()
    {
        // Given
        var publicPort = FreePort();
        var managementPort = FreePort();
        await using var app = Service(Environments.Production,
            $"http://127.0.0.1:{publicPort};http://127.0.0.1:{managementPort}",
            ("Listeners:EncryptedByMesh", "true"),
            ("HealthChecks:Port", managementPort.ToString(System.Globalization.CultureInfo.InvariantCulture)));

        await app.StartAsync(TestContext.CancellationToken);
        using var client = new HttpClient();

        async Task<HttpStatusCode> Status(int port, string path) =>
            (await client.GetAsync($"http://127.0.0.1:{port}{path}", TestContext.CancellationToken)).StatusCode;

        // Then
        Assert.AreEqual(HttpStatusCode.OK, await Status(managementPort, "/health"));
        Assert.AreEqual(HttpStatusCode.OK, await Status(managementPort, "/alive"));
        Assert.AreEqual(HttpStatusCode.NotFound, await Status(managementPort, "/api"));
        Assert.AreEqual(HttpStatusCode.NotFound, await Status(publicPort, "/health"));
        Assert.AreEqual(HttpStatusCode.OK, await Status(publicPort, "/api"));

        await app.StopAsync(TestContext.CancellationToken);
    }

    // Why: a probe every few seconds outnumbers the requests of a quiet service. Counted, the Worker's request rate
    // is its probes and nothing else, and every other service's error rate and latency are diluted by them.
    [TestMethod]
    [DataRow(true, DisplayName = "On the management port")]
    [DataRow(false, DisplayName = "Mapped beside the routes, in development")]
    public async Task HealthProbes_AreNotCountedAsRequests_AndRoutesAre(bool managementPort)
    {
        // Given
        var publicPort = FreePort();
        var probePort = managementPort ? FreePort() : publicPort;
        await using var app = managementPort
            ? Service(Environments.Production, $"http://127.0.0.1:{publicPort};http://127.0.0.1:{probePort}",
                ("Listeners:EncryptedByMesh", "true"),
                ("HealthChecks:Port", probePort.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            : Service(Environments.Development, $"http://127.0.0.1:{publicPort}");

        var counted = new ConcurrentQueue<string>();
        var meters = app.Services.GetRequiredService<IMeterFactory>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, subscribed) =>
        {
            if (instrument.Meter.Scope == meters && instrument.Name == "http.server.request.duration")
                subscribed.EnableMeasurementEvents(instrument);
        };
        // One entry per request counted; a probe on the management port matches no route, so it would have none.
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
        {
            var route = "(no route)";
            foreach (var tag in tags)
            {
                if (tag.Key == "http.route")
                    route = tag.Value?.ToString() ?? route;
            }

            counted.Enqueue(route);
        });
        listener.Start();

        await app.StartAsync(TestContext.CancellationToken);
        using var client = new HttpClient();

        // When
        await client.GetAsync($"http://127.0.0.1:{probePort}/health", TestContext.CancellationToken);
        await client.GetAsync($"http://127.0.0.1:{probePort}/alive", TestContext.CancellationToken);
        await client.GetAsync($"http://127.0.0.1:{publicPort}/api", TestContext.CancellationToken);
        await app.StopAsync(TestContext.CancellationToken);

        // Then
        Assert.AreSequenceEqual(["/api"], counted.ToList());
    }

    // Why: the management port is the one listener allowed to stay plain, because it answers nothing but health.
    // Counted as plain, it would make every chart install refuse to start over its own probe port.
    [TestMethod]
    public void TheManagementPort_IsNotAPlainListener_ButEveryOtherHttpOneIs()
    {
        var plain = PlainListenerGuard.PlainListeners(
            ["http://0.0.0.0:8081", "https://0.0.0.0:8443", "http://[::]:8080"], managementPort: 8081);

        Assert.AreSequenceEqual(["http://[::]:8080"], plain.ToList());
    }

    [TestMethod]
    public void ACertificateWithoutItsKey_IsRefused_NamingTheMissingKey()
    {
        var failures = new ListenersConfig { CertificatePath = "/etc/lembos/tls/tls.crt" }.Validate().ToList();

        Assert.ContainsSingle(failures);
        Assert.Contains("Listeners:PrivateKeyPath", failures[0]);
    }
}
