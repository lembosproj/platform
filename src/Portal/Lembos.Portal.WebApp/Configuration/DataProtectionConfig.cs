using System.Security.Cryptography.X509Certificates;
using Lembos.Core.Configuration;
using Lembos.ServiceDefaults;

namespace Lembos.Portal.WebApp.Configuration;

/// <summary>
/// The certificate that encrypts this Portal's Data Protection key ring at rest.
/// </summary>
/// <remarks>
/// The key ring is in Redis, which the Portal shares with Identity, next to the access and refresh tokens that it
/// encrypts. Unencrypted, the tokens and the key that decrypts them are one read apart. A separate type from
/// Identity's, because these are two different certificates. Losing the certificate signs everybody out, and their
/// sessions cannot be restored.
/// </remarks>
public sealed class DataProtectionConfig : IValidatableConfig
{
    public const string SectionName = "DataProtection";

    /// <summary>
    /// A PKCS#12 certificate, base64-encoded, whose key encrypts the key ring at rest.
    /// </summary>
    /// <remarks>
    /// A certificate because <c>ProtectKeysWithCertificate</c> is the framework's own encryptor. A raw key would need a
    /// hand-written <c>IXmlEncryptor</c>.
    /// </remarks>
    public string? KeyProtectionCertificateBase64 { get; set; }

    /// <summary>
    /// The same certificate as PEM, such as a TLS secret's <c>tls.crt</c>. Either form is accepted; see
    /// <see cref="KeyProtectionCertificate"/>.
    /// </summary>
    public string? KeyProtectionCertificatePem { get; set; }

    /// <summary>The PEM certificate's private key — a TLS secret's <c>tls.key</c>.</summary>
    public string? KeyProtectionPrivateKeyPem { get; set; }

    /// <summary>Whether a certificate was supplied at all, in either form.</summary>
    public bool HasKeyProtectionCertificate => KeyProtectionCertificate.IsSupplied(
        KeyProtectionCertificateBase64, KeyProtectionCertificatePem, KeyProtectionPrivateKeyPem);

    public X509Certificate2 GetKeyProtectionCertificate() => KeyProtectionCertificate.Load(
        KeyProtectionCertificateBase64, KeyProtectionCertificatePem, KeyProtectionPrivateKeyPem);

    /// <summary>
    /// What is wrong with the certificate, if one was supplied.
    /// </summary>
    /// <remarks>
    /// Shape only. Whether a certificate is required depends on the environment, so <c>AddPortalConfiguration</c>
    /// checks it.
    /// </remarks>
    public IEnumerable<string> Validate() => KeyProtectionCertificate.Validate(
        SectionName, KeyProtectionCertificateBase64, KeyProtectionCertificatePem, KeyProtectionPrivateKeyPem);
}
