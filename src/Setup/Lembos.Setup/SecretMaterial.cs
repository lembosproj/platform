using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Lembos.Setup;

/// <summary>
/// A certificate and its private key, both PEM: the two halves of a <c>kubernetes.io/tls</c> Secret.
/// </summary>
internal sealed record PemPair(string Certificate, string PrivateKey);

/// <summary>
/// Generates each type of secret material in the shape that the services read it in.
/// </summary>
/// <remarks>
/// The one generator for both deployments: the chart's setup job and the app host both call it, so a value
/// means the same thing under <c>aspire start</c> and in a cluster. Client secrets and the token encryption
/// key are 32 random bytes in base64, key pairs are 2048-bit RSA. Key pairs are PEM rather than PKCS#12
/// because that is what a TLS Secret holds and what the services accept beside PKCS#12 — see
/// <c>KeyProtectionCertificate</c>.
/// </remarks>
internal static class SecretMaterial
{
    private const string Lower = "abcdefghijkmnopqrstuvwxyz";
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Digits = "23456789";

    // None of these needs quoting in an environment variable, a connection string or a URL.
    private const string Symbols = "!#%+-=?@^_";

    /// <summary>32 random bytes, base64-encoded: a client secret, or the token encryption key.</summary>
    public static string Key256() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    /// <summary>
    /// An RSA-2048 private key, PKCS#8 PEM: what a machine client signs its token requests with, so that the
    /// Identity Server holds only the public half.
    /// </summary>
    public static string RsaPrivateKeyPem()
    {
        using var rsa = RSA.Create(2048);
        return rsa.ExportPkcs8PrivateKeyPem();
    }

    /// <summary>The public half of a PEM private key, as a SubjectPublicKeyInfo PEM.</summary>
    public static string PublicKeyOf(string privateKeyPem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        return rsa.ExportSubjectPublicKeyInfoPem();
    }

    /// <summary>
    /// Letters and digits only. For credentials put into connection strings, where a separator in the value would
    /// end it early.
    /// </summary>
    public static string Token(int length = 32) => RandomNumberGenerator.GetString(Lower + Upper + Digits, length);

    /// <summary>
    /// A password Identity's default policy accepts: at least three lower-case letters, an upper-case one,
    /// two digits and a symbol.
    /// </summary>
    public static string Password(int length = 24)
    {
        char[] required =
        [
            .. RandomNumberGenerator.GetItems<char>(Lower, 3),
            .. RandomNumberGenerator.GetItems<char>(Upper, 1),
            .. RandomNumberGenerator.GetItems<char>(Digits, 2),
            .. RandomNumberGenerator.GetItems<char>(Symbols, 1)
        ];

        var password = required
            .Concat(RandomNumberGenerator.GetItems<char>(Lower + Upper + Digits + Symbols, length - required.Length))
            .ToArray();

        // Shuffled, or every password would open with three lower-case letters.
        RandomNumberGenerator.Shuffle(password.AsSpan());

        return new string(password);
    }

    /// <summary>
    /// A self-signed key pair: the token-signing key, or a key-protection certificate.
    /// </summary>
    /// <remarks>
    /// Self-signed is right for both, because nothing validates a chain for them. They are key pairs with a
    /// wrapper rather than identities. Long-lived (ten years by default), because an expired key-protection
    /// certificate makes its key ring unreadable rather than causing a renewal.
    /// </remarks>
    public static PemPair SelfSigned(string subject, int validityDays)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            DistinguishedName(subject), key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment
                | X509KeyUsageFlags.DataEncipherment,
                critical: true));

        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(validityDays));

        return new PemPair(certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    /// <summary>
    /// A CA, and a server certificate it signed for <paramref name="hosts"/>.
    /// </summary>
    /// <remarks>
    /// For clusters with nothing to issue the ingress a certificate. The services reach Identity at its public
    /// origin, through that ingress, so they have to trust what it presents: the CA is what they are given.
    /// Its private key is not returned. Nothing re-issues from it, and a CA key sitting in a Secret is a way
    /// to mint certificates for any name.
    /// </remarks>
    public static (string CaCertificate, PemPair Server) IssuedByLocalCa(
        string caSubject,
        IReadOnlyList<string> hosts,
        int validityDays)
    {
        var (ca, server, _) = IssuedByLocalCa(caSubject, hosts, validityDays, clientSubject: null);
        return (ca, server);
    }

    /// <summary>
    /// A CA, a server certificate it signed for <paramref name="hosts"/>, and, when given a subject, a client
    /// certificate it signed at the same time, for a server that verifies its callers against the CA.
    /// </summary>
    /// <remarks>
    /// Under mutual TLS the server certificate carries client authentication too: a Temporal cluster's own
    /// services present it to one another, and to the frontend, as the caller rather than the callee.
    /// </remarks>
    public static (string CaCertificate, PemPair Server, PemPair? Client) IssuedByLocalCa(
        string caSubject,
        IReadOnlyList<string> hosts,
        int validityDays,
        string? clientSubject)
    {
        using var caKey = RSA.Create(2048);

        var caRequest = new CertificateRequest(
            DistinguishedName(caSubject), caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        caRequest.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
        caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));

        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = DateTimeOffset.UtcNow.AddDays(validityDays);

        using var ca = caRequest.CreateSelfSigned(notBefore, notAfter);

        using var serverKey = RSA.Create(2048);

        var serverRequest = new CertificateRequest(
            DistinguishedName(hosts[0]), serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        var names = new SubjectAlternativeNameBuilder();
        foreach (var host in hosts.Distinct(StringComparer.OrdinalIgnoreCase))
            names.AddDnsName(host);

        serverRequest.CertificateExtensions.Add(names.Build());
        serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        serverRequest.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        serverRequest.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                clientSubject is null ? [ServerAuthentication] : [ServerAuthentication, ClientAuthentication],
                false));

        using var server = serverRequest.Create(ca, notBefore, notAfter, RandomNumberGenerator.GetBytes(16));

        PemPair? client = null;

        if (clientSubject is not null)
        {
            using var clientKey = RSA.Create(2048);

            var clientRequest = new CertificateRequest(
                DistinguishedName(clientSubject), clientKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

            clientRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
            clientRequest.CertificateExtensions.Add(
                new X509KeyUsageExtension(
                    X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
            clientRequest.CertificateExtensions.Add(
                new X509EnhancedKeyUsageExtension([ClientAuthentication], false));

            using var issued = clientRequest.Create(ca, notBefore, notAfter, RandomNumberGenerator.GetBytes(16));

            client = new PemPair(issued.ExportCertificatePem(), clientKey.ExportPkcs8PrivateKeyPem());
        }

        return (ca.ExportCertificatePem(),
            new PemPair(server.ExportCertificatePem(), serverKey.ExportPkcs8PrivateKeyPem()),
            client);
    }

    /// <summary>Whether a certificate covers every one of <paramref name="hosts"/>, by name or by wildcard.</summary>
    public static bool Names(string certificatePem, IReadOnlyList<string> hosts)
    {
        using var certificate = X509Certificate2.CreateFromPem(certificatePem);

        var names = certificate.Extensions
            .OfType<X509SubjectAlternativeNameExtension>()
            .SelectMany(extension => extension.EnumerateDnsNames())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // A wildcard stands for exactly one label, the first.
        return hosts.All(host =>
            names.Contains(host) || host.IndexOf('.') is > 0 and var dot && names.Contains($"*{host[dot..]}"));
    }

    /// <summary>The first certificate of a PEM file that may hold several.</summary>
    public static string FirstCertificate(string pem) => pem[PemEncoding.Find(pem).Location];

    private static Oid ServerAuthentication => new("1.3.6.1.5.5.7.3.1");

    private static Oid ClientAuthentication => new("1.3.6.1.5.5.7.3.2");

    /// <summary>
    /// Accepts either a bare name or a full distinguished name, because values files are written both ways.
    /// </summary>
    private static string DistinguishedName(string subject) =>
        subject.Contains('=', StringComparison.Ordinal) ? subject : $"CN={subject}";
}
