using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Lembos.ServiceDefaults.Temporal;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Temporalio.Client;

namespace Lembos.Platform.Worker.Tests.Hosting;

/// <summary>
/// What a service presents to Temporal's frontend, and when it refuses to start without it.
/// </summary>
[TestClass]
public class TemporalConnectionTests
{
    private static (string Certificate, string PrivateKey) ClientCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Lembos platform", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        return (certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    private static HostApplicationBuilder Host(string environment, params (string Key, string Value)[] settings)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { EnvironmentName = environment });

        builder.Configuration.AddInMemoryCollection(
            settings.Append(("ConnectionStrings:temporal", "temporal:7233"))
                .ToDictionary(entry => entry.Item1, string? (entry) => entry.Item2));

        return builder;
    }

    // Why: a frontend that accepts anonymous callers lets anything that can dial it start, signal or terminate
    // the platform's workflows. A deployment that forgot the certificate must not come up as one of them.
    [TestMethod]
    public void OutsideDevelopment_AHostWithNoCredentialRefusesToStart_NamingTheKeys()
    {
        // Given
        var builder = Host(Environments.Production);

        // When
        var refused = Assert.ThrowsExactly<InvalidOperationException>(() => builder.AddTemporalClient());

        // Then
        Assert.Contains("Temporal:ClientCertificatePem", refused.Message);
        Assert.Contains("Temporal:ApiKey", refused.Message);
    }

    [TestMethod]
    public void OutsideDevelopment_AnApiKeyIsACredential()
    {
        var builder = Host(Environments.Production, ("Temporal:ApiKey", "cloud-key"));

        builder.AddTemporalClient();
    }

    // Why: a certificate without its key is presented as nothing, and the frontend's refusal would read as a
    // network fault rather than as the missing setting.
    [TestMethod]
    public void ACertificateWithoutItsKey_IsRefused_NamingTheMissingKey()
    {
        var (certificate, _) = ClientCertificate();

        var failures = new TemporalConfig { ClientCertificatePem = certificate }.Validate().ToList();

        Assert.ContainsSingle(failures);
        Assert.Contains("Temporal:ClientPrivateKeyPem", failures[0]);
    }

    // Why: the certificate and the CA have to reach the connection, or the setting is decoration and the
    // frontend refuses the host it was meant to admit.
    [TestMethod]
    public void TheCertificateAndTheCa_ReachTheConnection_AndTurnTlsOn()
    {
        // Given
        var (certificate, key) = ClientCertificate();
        var config = new TemporalConfig
        {
            ServerCaCertificatePem = certificate,
            ClientCertificatePem = certificate,
            ClientPrivateKeyPem = key,
            ServerName = "lembos-temporal"
        };
        var options = new TemporalClientConnectOptions("temporal:7233");

        // When
        config.ApplyTo(options);

        // Then
        Assert.IsEmpty(config.Validate());
        Assert.IsNotNull(options.Tls);
        Assert.AreEqual("lembos-temporal", options.Tls.Domain);
        Assert.IsNotNull(options.Tls.ClientCert);
        Assert.IsNotNull(options.Tls.ClientPrivateKey);
        Assert.IsNotNull(options.Tls.ServerRootCACert);
    }

    // Why: Temporal Cloud authenticates by key over TLS to a publicly trusted frontend. Sent without TLS the key
    // would cross the network in clear; sent with a CA nobody gave, the connection would fail.
    [TestMethod]
    public void AnApiKey_TurnsTlsOnWithTheSystemRoots()
    {
        var options = new TemporalClientConnectOptions("namespace.tmprl.cloud:7233");

        new TemporalConfig { ApiKey = "cloud-key" }.ApplyTo(options);

        Assert.AreEqual("cloud-key", options.ApiKey);
        Assert.IsNotNull(options.Tls);
        Assert.IsNull(options.Tls.ServerRootCACert);
    }

    // Why: under the app host a developer may still run against a plain local server; Development is the one
    // place an unauthenticated connection is allowed, and it must stay plain rather than fail a handshake.
    [TestMethod]
    public void NothingConfigured_LeavesTheConnectionPlain()
    {
        var options = new TemporalClientConnectOptions("localhost:7233");

        new TemporalConfig().ApplyTo(options);

        Assert.IsNull(options.Tls);
        Assert.IsNull(options.ApiKey);
    }
}
