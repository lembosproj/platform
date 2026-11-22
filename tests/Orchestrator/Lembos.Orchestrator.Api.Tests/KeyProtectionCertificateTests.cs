using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Lembos.Orchestrator.Api.Configuration;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// The two forms a key-protection certificate is accepted in.
/// </summary>
/// <remarks>
/// Asserted through the Orchestrator's own section because that is what the binder fills, but the rule is
/// the shared one every service with a key ring applies.
/// </remarks>
[TestClass]
public class KeyProtectionCertificateTests
{
    private static X509Certificate2 SelfSigned()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    private static (string Certificate, string PrivateKey) Pem(X509Certificate2 certificate) =>
        (certificate.ExportCertificatePem(), certificate.GetRSAPrivateKey()!.ExportRSAPrivateKeyPem());

    // Why: a TLS secret is what a cluster has. Without this form the chart would need an init container to
    // run openssl, in images that deliberately ship no shell.
    [TestMethod]
    public void APemPairIsAcceptedAndCarriesItsPrivateKey()
    {
        // Given
        using var source = SelfSigned();
        var (certificate, privateKey) = Pem(source);

        var config = new DataProtectionConfig
        {
            KeyProtectionCertificatePem = certificate,
            KeyProtectionPrivateKeyPem = privateKey
        };

        // When
        var failures = config.Validate().ToList();
        using var loaded = config.GetKeyProtectionCertificate();

        // Then
        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
        Assert.IsTrue(config.HasKeyProtectionCertificate);
        Assert.IsTrue(loaded.HasPrivateKey);
        Assert.AreEqual(source.Thumbprint, loaded.Thumbprint);
    }

    [TestMethod]
    public void TheGeneratedPkcs12FormStillLoads()
    {
        // Given
        using var source = SelfSigned();
        var config = new DataProtectionConfig
        {
            KeyProtectionCertificateBase64 = Convert.ToBase64String(source.Export(X509ContentType.Pkcs12))
        };

        // When
        var failures = config.Validate().ToList();

        // Then
        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
    }

    // Why: half a pair is otherwise "a certificate was supplied" to the required-outside-development check,
    // and fails only at composition — after the database is up.
    [TestMethod]
    public void HalfAPemPairIsRefusedNamingTheMissingHalf()
    {
        // Given
        using var source = SelfSigned();
        var config = new DataProtectionConfig { KeyProtectionCertificatePem = Pem(source).Certificate };

        // When
        var failures = config.Validate().ToList();

        // Then
        Assert.HasCount(1, failures);
        Assert.Contains(nameof(DataProtectionConfig.KeyProtectionPrivateKeyPem), failures[0]);
    }

    // Why: two certificates for one key ring means somebody believes the other one is in force, and a ring
    // written under the winner is unreadable to the copy they kept.
    [TestMethod]
    public void BothFormsAtOnceAreRefused()
    {
        // Given
        using var source = SelfSigned();
        var (certificate, privateKey) = Pem(source);

        var config = new DataProtectionConfig
        {
            KeyProtectionCertificateBase64 = Convert.ToBase64String(source.Export(X509ContentType.Pkcs12)),
            KeyProtectionCertificatePem = certificate,
            KeyProtectionPrivateKeyPem = privateKey
        };

        // When
        var failures = config.Validate().ToList();

        // Then
        Assert.HasCount(1, failures);
        Assert.Contains("one form only", failures[0]);
    }
}
