using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lembos.Setup;

/// <summary>
/// What the chart asks for: every Secret the release needs, and how each value in it is decided.
/// </summary>
/// <remarks>
/// Rendered by the chart into the setup job's own Secret, because it carries the values given inline in
/// <c>values.yaml</c>. The order of <see cref="Secrets"/> matters: an entry may copy a value from a Secret
/// listed earlier.
/// </remarks>
internal sealed record SetupSpec(
    IReadOnlyList<SecretSpec> Secrets,
    IReadOnlyDictionary<string, string>? Labels = null)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static SetupSpec Parse(string json) =>
        JsonSerializer.Deserialize<SetupSpec>(json, Options)
        ?? throw new InvalidOperationException("The setup spec is empty.");
}

/// <summary>
/// One Secret. Exactly one of <see cref="Entries"/>, <see cref="KeyPair"/> and <see cref="LocalCa"/> describes
/// its contents.
/// </summary>
internal sealed record SecretSpec(
    string Name,
    string Type,
    IReadOnlyList<EntrySpec>? Entries = null,
    KeyPairSpec? KeyPair = null,
    LocalCaSpec? LocalCa = null);

/// <summary>
/// One key of a Secret: a value given inline, copied from another Secret, the public half of a private key, or
/// generated.
/// </summary>
internal sealed record EntrySpec(
    string Key,
    string? Value = null,
    Generator? Generate = null,
    SecretKeyRef? CopyFrom = null,
    SecretKeyRef? PublicKeyOf = null);

internal sealed record SecretKeyRef(string Secret, string Key);

internal enum Generator
{
    /// <summary>32 random bytes, base64. Client secrets and the token encryption key.</summary>
    Key256,

    /// <summary>Letters and digits. For credentials put into connection strings.</summary>
    Token,

    /// <summary>A password Identity's policy accepts.</summary>
    Password,

    /// <summary>An RSA-2048 private key, PKCS#8 PEM. What a machine client signs its token requests with.</summary>
    RsaPrivateKey
}

/// <summary>A self-signed key pair, or the one given as PEM.</summary>
internal sealed record KeyPairSpec(
    string Subject,
    int ValidityDays = 3650,
    string? Certificate = null,
    string? PrivateKey = null);

/// <summary>
/// A server certificate for <see cref="Hosts"/>, and the CA that signed it in a Secret of its own
/// (<see cref="CaSecret"/>, key <c>ca.crt</c>) for the services to trust.
/// </summary>
/// <param name="Client">
/// A client certificate the same CA signs in the same run, for a server that requires one (mutual TLS). In
/// this run or never: the CA's key is not kept, so a certificate it signs later cannot exist.
/// </param>
/// <param name="Bundle">
/// Also writes <c>tls.pem</c>, the certificate followed by its key, for a server that reads both from one file,
/// such as HAProxy in front of a highly available Redis.
/// </param>
internal sealed record LocalCaSpec(
    string CaSecret,
    string CaSubject,
    IReadOnlyList<string> Hosts,
    int ValidityDays = 825,
    ClientCertificateSpec? Client = null,
    bool Bundle = false);

/// <summary>A client certificate, in a <c>kubernetes.io/tls</c> Secret of its own beside the server's.</summary>
internal sealed record ClientCertificateSpec(string Secret, string Subject);
