using System.Security.Cryptography.X509Certificates;
using Lembos.Core.Configuration;
using Lembos.ServiceDefaults;

namespace Lembos.Orchestrator.Api.Configuration;

/// <summary>
/// The certificate that encrypts the Orchestrator's Data Protection key ring at rest.
/// </summary>
/// <remarks>
/// The same decision that Identity and the Portal made, reached here for a different reason. This ring protects
/// no cookies. It protects the credential material of every connected execution target: the keys and tokens that
/// the platform uses to reach an organization's cloud accounts.
/// <para>
/// The ring lives in the Orchestrator's own database, beside the ciphertext it unlocks. If the ring is not
/// encrypted, read access to one database is read access to every account the platform can reach. That is why a
/// certificate is required outside development rather than only advised.
/// </para>
/// <para>
/// Losing it cannot be recovered from. Every stored credential becomes unreadable and has to be entered again.
/// Identity's signing key carries the same risk, and that is why both are generated once and kept, rather than
/// generated for each run.
/// </para>
/// </remarks>
public sealed class DataProtectionConfig : IValidatableConfig
{
    public const string SectionName = "DataProtection";

    /// <summary>
    /// A PKCS#12 certificate, base64-encoded, whose key encrypts the key ring at rest.
    /// </summary>
    /// <remarks>
    /// A certificate, because <c>ProtectKeysWithCertificate</c> is the framework's own encryptor. A raw symmetric
    /// key would mean writing an <c>IXmlEncryptor</c> by hand, which is home-made cryptography in front of every
    /// credential this service stores.
    /// </remarks>
    public string? KeyProtectionCertificateBase64 { get; set; }

    /// <summary>
    /// The same certificate as PEM, as in a TLS secret's <c>tls.crt</c>. Either form works; see
    /// <see cref="KeyProtectionCertificate"/>.
    /// </summary>
    public string? KeyProtectionCertificatePem { get; set; }

    /// <summary>The PEM certificate's private key, as in a TLS secret's <c>tls.key</c>.</summary>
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
    /// Shape only. Whether a certificate is <em>required</em> depends on the environment, which this type cannot
    /// see. That rule lives in the Data Protection section of <c>Program.cs</c>, next to the builder that knows the
    /// environment.
    /// </remarks>
    public IEnumerable<string> Validate() => KeyProtectionCertificate.Validate(
        SectionName, KeyProtectionCertificateBase64, KeyProtectionCertificatePem, KeyProtectionPrivateKeyPem);
}
