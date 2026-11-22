using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Lembos.Core.Configuration;
using Temporalio.Client;

namespace Lembos.ServiceDefaults.Temporal;

/// <summary>
/// How a service proves itself to the Temporal frontend, and how it knows the frontend is the right one.
/// </summary>
/// <remarks>
/// Anyone on the network who can connect to a frontend can start, signal or terminate a workflow through it, and
/// every cross-service write in this platform is a workflow (ADR007). So outside Development a host refuses to start
/// without a credential: a client certificate that the frontend verifies (mutual TLS, which the chart's own Temporal
/// requires), or an API key (Temporal Cloud). Either one turns TLS on.
/// <para>
/// PEM text rather than file paths, as for the Data Protection certificates. In a cluster each value is a key of a
/// <c>kubernetes.io/tls</c> Secret that the chart passes as an environment variable. Under the app host each value is
/// a parameter.
/// </para>
/// </remarks>
public sealed class TemporalConfig : IValidatableConfig
{
    public const string SectionName = "Temporal";

    /// <summary>
    /// The CA that the frontend's certificate chains to. When it is empty, the system's roots are trusted, as Temporal
    /// Cloud needs.
    /// </summary>
    public string? ServerCaCertificatePem { get; set; }

    /// <summary>
    /// The name the frontend's certificate is checked against, when it is not the host that the client connects to.
    /// This is for a frontend reached by an address that its certificate does not carry.
    /// </summary>
    public string? ServerName { get; set; }

    /// <summary>The certificate presented to a frontend that requires one.</summary>
    public string? ClientCertificatePem { get; set; }

    /// <summary>The private key of <see cref="ClientCertificatePem"/>.</summary>
    public string? ClientPrivateKeyPem { get; set; }

    /// <summary>A Temporal Cloud API key, sent with every call.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Whether a credential the frontend can check was supplied.</summary>
    public bool Authenticates => HasClientCertificate || !string.IsNullOrWhiteSpace(ApiKey);

    private bool HasClientCertificate => !string.IsNullOrWhiteSpace(ClientCertificatePem);

    private bool UsesTls =>
        Authenticates || !string.IsNullOrWhiteSpace(ServerCaCertificatePem) || !string.IsNullOrWhiteSpace(ServerName);

    public IEnumerable<string> Validate()
    {
        var hasKey = !string.IsNullOrWhiteSpace(ClientPrivateKeyPem);

        if (HasClientCertificate != hasKey)
        {
            var missing = HasClientCertificate ? nameof(ClientPrivateKeyPem) : nameof(ClientCertificatePem);
            yield return $"{SectionName}:{missing} is required beside "
                         + $"{SectionName}:{(HasClientCertificate ? nameof(ClientCertificatePem) : nameof(ClientPrivateKeyPem))}: "
                         + "a client certificate is presented with its key or not at all.";
        }
        else if (HasClientCertificate)
        {
            string? failure = null;

            try
            {
                using var _ = X509Certificate2.CreateFromPem(ClientCertificatePem, ClientPrivateKeyPem);
            }
            catch (CryptographicException error)
            {
                failure = $"{SectionName}:{nameof(ClientCertificatePem)} and {nameof(ClientPrivateKeyPem)} are not a "
                          + $"certificate and its private key in PEM: {error.Message}";
            }

            if (failure is not null)
                yield return failure;
        }

        if (!string.IsNullOrWhiteSpace(ServerCaCertificatePem))
        {
            string? failure = null;

            try
            {
                using var _ = X509Certificate2.CreateFromPem(ServerCaCertificatePem);
            }
            catch (CryptographicException error)
            {
                failure = $"{SectionName}:{nameof(ServerCaCertificatePem)} is not a certificate in PEM: {error.Message}";
            }

            if (failure is not null)
                yield return failure;
        }
    }

    /// <summary>
    /// The refusal that a host outside Development gives when nothing here would let the frontend tell the host apart
    /// from anyone else on the network.
    /// </summary>
    public string? RefusalOutsideDevelopment() => Authenticates
        ? null
        : $"{SectionName}:{nameof(ClientCertificatePem)} (with {nameof(ClientPrivateKeyPem)}) or {SectionName}:{nameof(ApiKey)} "
          + "is required outside Development. Without one this service reaches Temporal as an anonymous caller, and so "
          + "does anything else that can dial the frontend: start, signal and terminate the platform's workflows. The "
          + "chart supplies the client certificate its own Temporal requires; Temporal Cloud issues API keys.";

    /// <summary>Applies the TLS settings and the API key to a connection about to be made.</summary>
    public void ApplyTo(TemporalClientConnectOptions options)
    {
        if (!string.IsNullOrWhiteSpace(ApiKey))
            options.ApiKey = ApiKey;

        if (!UsesTls)
            return;

        options.Tls = new TlsOptions
        {
            ServerRootCACert = Bytes(ServerCaCertificatePem),
            Domain = string.IsNullOrWhiteSpace(ServerName) ? null : ServerName,
            ClientCert = Bytes(ClientCertificatePem),
            ClientPrivateKey = Bytes(ClientPrivateKeyPem)
        };

        static byte[]? Bytes(string? pem) => string.IsNullOrWhiteSpace(pem) ? null : Encoding.ASCII.GetBytes(pem);
    }
}
