using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Lembos.ServiceDefaults;

namespace Lembos.Setup.Tests;

[TestClass]
public class SecretMaterialTests
{
    // Why: Identity refuses to seed an administrator whose password fails its policy, and says so only in its
    // own log — the install looks healthy and nobody can sign in.
    [TestMethod]
    public void AGeneratedPasswordSatisfiesIdentitysPolicy()
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            // When
            var password = SecretMaterial.Password();

            // Then
            Assert.IsGreaterThanOrEqualTo(14, password.Length);
            Assert.IsGreaterThanOrEqualTo(3, password.Count(char.IsLower));
            Assert.IsGreaterThanOrEqualTo(1, password.Count(char.IsUpper));
            Assert.IsGreaterThanOrEqualTo(2, password.Count(char.IsDigit));
            Assert.IsGreaterThanOrEqualTo(1, password.Count(c => !char.IsLetterOrDigit(c)));
        }
    }

    // Why: tokens are spliced into connection strings, where a ';' or ',' would end the value early.
    [TestMethod]
    public void ATokenIsLettersAndDigitsOnly()
    {
        var token = SecretMaterial.Token();

        Assert.HasCount(32, token);
        Assert.IsTrue(token.All(char.IsLetterOrDigit), token);
    }

    [TestMethod]
    public void AKey256Is32BytesOfBase64()
    {
        Assert.HasCount(32, Convert.FromBase64String(SecretMaterial.Key256()));
    }

    // Why: the services read this pair through KeyProtectionCertificate; a format the tool writes and the
    // service cannot read fails only when a pod starts.
    [TestMethod]
    public void ASelfSignedPairLoadsAsAKeyProtectionCertificate()
    {
        // Given
        var pair = SecretMaterial.SelfSigned("Lembos Data Protection", 3650);

        // When
        var failures = KeyProtectionCertificate.Validate("DataProtection", null, pair.Certificate, pair.PrivateKey).ToList();
        using var loaded = KeyProtectionCertificate.Load(null, pair.Certificate, pair.PrivateKey);

        // Then
        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
        Assert.IsTrue(loaded.HasPrivateKey);
        Assert.AreEqual("CN=Lembos Data Protection", loaded.Subject);
        Assert.IsGreaterThan(DateTime.UtcNow.AddYears(9), loaded.NotAfter.ToUniversalTime());
    }

    // Why: Identity imports its signing key with ImportFromPem, which is the reader this has to satisfy.
    [TestMethod]
    public void ASelfSignedPairsKeyImportsAsTheSigningKey()
    {
        var pair = SecretMaterial.SelfSigned("Lembos Identity Signing", 3650);

        using var rsa = RSA.Create();
        rsa.ImportFromPem(pair.PrivateKey);

        Assert.AreEqual(2048, rsa.KeySize);
    }

    // Why: the services trust the CA to reach Identity through the ingress. A server certificate that does
    // not chain to it, or does not name the host, fails every token request with a TLS error.
    [TestMethod]
    public void TheLocalCaIssuesACertificateThatChainsToItForEveryHost()
    {
        // Given
        string[] hosts = ["*.lembos.localhost", "lembos.localhost"];

        // When
        var (ca, server) = SecretMaterial.IssuedByLocalCa("Lembos local CA", hosts, 825);

        // Then
        using var authority = X509Certificate2.CreateFromPem(ca);
        using var certificate = X509Certificate2.CreateFromPem(server.Certificate, server.PrivateKey);

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(authority);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;

        Assert.IsTrue(chain.Build(certificate), string.Join("; ", chain.ChainStatus.Select(s => s.StatusInformation)));
        Assert.IsTrue(certificate.MatchesHostname("identity.lembos.localhost"));
        Assert.IsTrue(certificate.MatchesHostname("lembos.localhost"));
    }

    // Why: Temporal verifies the platform's client certificate against the CA its own certificate chains to,
    // and its services present their server certificate to one another as clients. A client certificate from
    // another CA, or a server certificate without client authentication, is a frontend that refuses every
    // caller — the platform's services and Temporal's own worker alike.
    [TestMethod]
    public void UnderMutualTls_BothCertificatesChainToOneCa_AndTheServerCanAlsoBeACaller()
    {
        // When
        var (ca, server, client) = SecretMaterial.IssuedByLocalCa(
            "Lembos Temporal CA", ["lembos-temporal"], 825, clientSubject: "Lembos platform");

        // Then
        Assert.IsNotNull(client);
        using var authority = X509Certificate2.CreateFromPem(ca);
        using var serverCertificate = X509Certificate2.CreateFromPem(server.Certificate, server.PrivateKey);
        using var clientCertificate = X509Certificate2.CreateFromPem(client.Certificate, client.PrivateKey);

        foreach (var certificate in new[] { serverCertificate, clientCertificate })
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(authority);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            Assert.IsTrue(chain.Build(certificate), string.Join("; ", chain.ChainStatus.Select(s => s.StatusInformation)));
        }

        Assert.AreSequenceEqual(["1.3.6.1.5.5.7.3.1", "1.3.6.1.5.5.7.3.2"], Usages(serverCertificate));
        Assert.AreSequenceEqual(["1.3.6.1.5.5.7.3.2"], Usages(clientCertificate));

        static List<string?> Usages(X509Certificate2 certificate) =>
        [
            .. certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single()
                .EnhancedKeyUsages.Cast<Oid>().Select(usage => usage.Value)
        ];
    }

    // Why: the Worker imports it as PKCS#8 and Identity derives the public half from it; a key in any other
    // encoding would fail on startup, in a service, far from the tool that made it.
    [TestMethod]
    public void AGeneratedPrivateKey_IsPkcs8_AndYieldsItsPublicHalf()
    {
        // When
        var privateKey = SecretMaterial.RsaPrivateKeyPem();
        var publicKey = SecretMaterial.PublicKeyOf(privateKey);

        // Then
        Assert.StartsWith("-----BEGIN PRIVATE KEY-----", privateKey);
        Assert.StartsWith("-----BEGIN PUBLIC KEY-----", publicKey);

        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKey);
        Assert.AreEqual(2048, rsa.KeySize);
        Assert.AreEqual(publicKey, rsa.ExportSubjectPublicKeyInfoPem());
    }
}
