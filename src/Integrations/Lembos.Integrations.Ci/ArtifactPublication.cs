using System.Security.Cryptography;
using System.Text;
using Lembos.Identity.Client;

namespace Lembos.Integrations.Ci;

/// <summary>Where the platform is, and the service account a pipeline signs in as.</summary>
internal sealed record PlatformConnection(
    string ClientId,
    SigningKey Key,
    Uri IdentityUrl,
    Uri OrchestratorUrl)
{
    /// <summary>
    /// The connection, or null when an input is missing or wrong. Each problem is recorded on the inputs.
    /// </summary>
    public static PlatformConnection? Read(PipelineInputs inputs)
    {
        var clientId = inputs.Required("client-id");
        var key = ReadKey(inputs, inputs.Required("private-key"));
        var identity = inputs.RequiredUrl("identity-url");
        var orchestrator = inputs.RequiredUrl("orchestrator-url");

        return key is null || identity is null || orchestrator is null || inputs.Problems.Count > 0
            ? null
            : new PlatformConnection(clientId, key, identity, orchestrator);
    }

    // Checked before anything is sent: a key pasted without its header line, or the public half by mistake,
    // otherwise surfaces as an invalid_client from the token endpoint that says nothing about why.
    private static SigningKey? ReadKey(PipelineInputs inputs, string value)
    {
        if (value.Length == 0)
            return null;

        try
        {
            return SigningKey.FromPem(Pem(value));
        }
        catch (CryptographicException)
        {
            inputs.Invalid(
                "'private-key' is not a PEM private key. Paste the whole downloaded <client id>.pem, "
                + "BEGIN and END lines included, or its base64 encoding.");
            return null;
        }
    }

    // GitLab masks only a value on one line without spaces, and Azure Pipelines a secret typed into one line, so
    // there the key is kept base64-encoded; a value with no PEM header is read as that encoding.
    private static string Pem(string value)
    {
        if (value.Contains("-----BEGIN", StringComparison.Ordinal))
            return value;

        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(value));
        }
        catch (FormatException)
        {
            return value;
        }
    }
}

/// <summary>
/// One build to register: which component it builds, the bytes, and where they came from.
/// </summary>
/// <param name="Component">The component's id, or its qualified name such as <c>ordering/order-api</c>.</param>
internal sealed record ArtifactPublication(
    string Component,
    string Repository,
    string Digest,
    string? Tag,
    string SourceRepository,
    string SourceCommit,
    string? SourceRef,
    string? BuildRef,
    string? SignatureRef,
    string? SbomRef)
{
    public static ArtifactPublication Read(PipelineInputs inputs) =>
        new(
            inputs.Required("component"),
            inputs.Required("repository"),
            inputs.Required("digest"),
            inputs.Optional("tag"),
            inputs.Required("source-repository"),
            inputs.Required("source-commit"),
            inputs.Optional("source-ref"),
            inputs.Optional("build-ref"),
            inputs.Optional("signature-ref"),
            inputs.Optional("sbom-ref"));

    /// <summary>The component's id, when the pipeline gave one. The platform resolves a name.</summary>
    public Guid? ComponentId => Guid.TryParse(Component, out var id) ? id : null;
}
