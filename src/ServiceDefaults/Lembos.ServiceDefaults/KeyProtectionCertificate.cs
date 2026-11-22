using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Lembos.ServiceDefaults;

/// <summary>
/// The certificate that encrypts a service's Data Protection key ring, in either form a deployment can
/// hand it over in.
/// </summary>
/// <remarks>
/// PEM is what the setup tool generates, for the chart and the app host alike, and what a
/// <c>kubernetes.io/tls</c> secret — issued by cert-manager or created by an operator — carries as
/// <c>tls.crt</c> and <c>tls.key</c>. PKCS#12 is what a certificate exported from a store usually is. Accepting
/// both lets the same certificate arrive however it was made, without an init container whose only job is
/// running openssl in an image that otherwise has no shell.
/// <para>
/// Each service still declares its own <c>DataProtection</c> section, because these are separate
/// certificates no deployment should be able to conflate. This is only the rule they share for reading one.
/// </para>
/// </remarks>
public static class KeyProtectionCertificate
{
    public const string Pkcs12Key = "KeyProtectionCertificateBase64";
    public const string CertificatePemKey = "KeyProtectionCertificatePem";
    public const string PrivateKeyPemKey = "KeyProtectionPrivateKeyPem";

    /// <summary>Whether any part of a certificate was supplied, in either form.</summary>
    public static bool IsSupplied(string? pkcs12Base64, string? certificatePem, string? privateKeyPem) =>
        !string.IsNullOrWhiteSpace(pkcs12Base64)
        || !string.IsNullOrWhiteSpace(certificatePem)
        || !string.IsNullOrWhiteSpace(privateKeyPem);

    public static X509Certificate2 Load(string? pkcs12Base64, string? certificatePem, string? privateKeyPem) =>
        !string.IsNullOrWhiteSpace(pkcs12Base64)
            // LoadPkcs12 rather than the X509Certificate2 constructor, which is obsolete from .NET 9: the
            // constructor guesses the format from the bytes, and the loader is told.
            ? X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(pkcs12Base64), password: null)
            : X509Certificate2.CreateFromPem(certificatePem, privateKeyPem);

    /// <summary>
    /// What is wrong with the certificate, if one was supplied.
    /// </summary>
    /// <remarks>
    /// Shape only: whether one is <em>required</em> depends on the environment, which each service decides
    /// next to the builder that knows it.
    /// <para>
    /// Loaded rather than merely decoded. A blob that is not a certificate, or one carrying no private key,
    /// would otherwise pass here and throw at composition — after the database or Redis is up, which is the
    /// slowest moment to learn it.
    /// </para>
    /// </remarks>
    /// <param name="section">The configuration path the three keys sit under, so a failure names the key.</param>
    public static IEnumerable<string> Validate(
        string section,
        string? pkcs12Base64,
        string? certificatePem,
        string? privateKeyPem)
    {
        var hasPkcs12 = !string.IsNullOrWhiteSpace(pkcs12Base64);
        var hasCertificatePem = !string.IsNullOrWhiteSpace(certificatePem);
        var hasPrivateKeyPem = !string.IsNullOrWhiteSpace(privateKeyPem);

        if (!hasPkcs12 && !hasCertificatePem && !hasPrivateKeyPem)
            yield break;

        // Refused rather than ranked. Two certificates for one key ring means somebody believes the other one
        // is in force, and the ring written under whichever wins is unreadable to the one they kept a copy of.
        if (hasPkcs12 && (hasCertificatePem || hasPrivateKeyPem))
        {
            yield return
                $"{section}:{Pkcs12Key} and {section}:{CertificatePemKey}/{PrivateKeyPemKey} are both set. "
                + "Supply the certificate in one form only.";

            yield break;
        }

        if (!hasPkcs12 && hasCertificatePem != hasPrivateKeyPem)
        {
            var missing = hasCertificatePem ? PrivateKeyPemKey : CertificatePemKey;

            yield return
                $"{section}:{missing} is missing. A PEM certificate needs both halves — {CertificatePemKey} "
                + $"and {PrivateKeyPemKey}, the tls.crt and tls.key of a TLS secret.";

            yield break;
        }

        if (hasPkcs12 && !Convert.TryFromBase64String(pkcs12Base64!, new byte[pkcs12Base64!.Length], out _))
        {
            yield return $"{section}:{Pkcs12Key} is not valid base64.";
            yield break;
        }

        var form = hasPkcs12 ? $"{Pkcs12Key} as a PKCS#12" : $"{CertificatePemKey}/{PrivateKeyPemKey} as a PEM";
        X509Certificate2? loaded = null;
        string? failure = null;

        try
        {
            loaded = Load(pkcs12Base64, certificatePem, privateKeyPem);
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            failure = $"{section}:{form} certificate could not be read: {exception.Message}";
        }

        if (failure is not null)
        {
            yield return failure;
            yield break;
        }

        using (loaded)
        {
            if (!loaded!.HasPrivateKey)
            {
                yield return
                    $"{section}:{Pkcs12Key} carries no private key, so it can encrypt the key ring but never "
                    + "decrypt it.";
            }
        }
    }
}
