using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Lembos.Core.Configuration;

namespace Lembos.ServiceDefaults;

/// <summary>
/// What encrypts the traffic arriving at this service's listeners (ADR009).
/// </summary>
/// <remarks>
/// Every request a Lembos service answers carries a credential — a bearer token, a session cookie, a client
/// secret on its way to the token endpoint — and a cluster network is not a trust boundary: whatever runs on
/// it can read a plain-HTTP hop. So outside Development a service refuses to start with a plain listener other
/// than its management port, unless one of two things is stated here: the certificate its HTTPS listeners
/// present, or that a service mesh encrypts the hop instead.
/// <para>
/// Under the app host neither applies. The gateway terminates TLS in front of every service on a loopback
/// connection, and the host started both ends of it. That is the case Development is exempt for.
/// </para>
/// </remarks>
public sealed class ListenersConfig : IValidatableConfig
{
    public const string SectionName = "Listeners";

    /// <summary>
    /// The PEM certificate every HTTPS listener presents — a mounted <c>kubernetes.io/tls</c> Secret's
    /// <c>tls.crt</c>. Read again when the file changes, so a renewed certificate is served without a restart.
    /// </summary>
    public string? CertificatePath { get; set; }

    /// <summary>The PEM private key of <see cref="CertificatePath"/> — the Secret's <c>tls.key</c>.</summary>
    public string? PrivateKeyPath { get; set; }

    /// <summary>
    /// States that a service mesh (its sidecar or node proxy) encrypts every hop to this pod, so the listener itself
    /// speaks plain HTTP to a proxy in the same network namespace.
    /// </summary>
    /// <remarks>
    /// A statement, not something the service can check: it cannot see the mesh. It exists so the alternative
    /// is a decision written in a deployment's values rather than the absence of a certificate.
    /// </remarks>
    public bool EncryptedByMesh { get; set; }

    public bool HasCertificate => !string.IsNullOrWhiteSpace(CertificatePath);

    public IEnumerable<string> Validate()
    {
        var hasKey = !string.IsNullOrWhiteSpace(PrivateKeyPath);

        if (HasCertificate != hasKey)
        {
            var (given, missing) = HasCertificate
                ? (nameof(CertificatePath), nameof(PrivateKeyPath))
                : (nameof(PrivateKeyPath), nameof(CertificatePath));

            yield return $"{SectionName}:{missing} is required beside {SectionName}:{given}.";
            yield break;
        }

        if (HasCertificate && EncryptedByMesh)
        {
            yield return $"{SectionName}:{nameof(CertificatePath)} is set beside {SectionName}:{nameof(EncryptedByMesh)}. "
                         + "Either the listener encrypts or the mesh does — say which.";
        }

        if (!HasCertificate)
            yield break;

        string? failure = null;

        try
        {
            using var _ = Load();
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException)
        {
            failure = $"{SectionName}:{nameof(CertificatePath)} and {nameof(PrivateKeyPath)} could not be read as a "
                      + $"certificate and its private key in PEM: {error.Message}";
        }

        if (failure is not null)
            yield return failure;
    }

    internal X509Certificate2 Load() => X509Certificate2.CreateFromPemFile(CertificatePath!, PrivateKeyPath);
}
