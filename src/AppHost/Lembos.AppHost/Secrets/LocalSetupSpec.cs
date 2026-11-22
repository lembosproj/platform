using Lembos.AppHost.Platform;
using Lembos.Core.Authorization;
using Lembos.Setup;

namespace Lembos.AppHost.Secrets;

/// <summary>
/// One value of the local spec: the Secret and key the chart keeps it under, and the parameter the app host reads it
/// from.
/// </summary>
internal sealed record LocalSecret(string Secret, string Type, string Key, string Parameter);

/// <summary>The secrets <c>aspire start</c> needs, as the chart's setup job would be asked for them.</summary>
/// <remarks>
/// Mirrors the setup spec that the chart in lembosproj/deploy renders for a simple install of a release named
/// <c>lembos</c>: the same Secrets, keys and generators. Only where a value is stored differs: <see cref="Layout"/>
/// names the user-secrets parameter each key is kept in. Nothing compares the two, so a secret added here is added
/// to the chart's <c>templates/setup/_spec.tpl</c> too.
/// </remarks>
internal sealed class LocalSetupSpec
{
    internal const string Tls = "kubernetes.io/tls";

    private const string Opaque = "Opaque";
    private const string PlatformSecret = "lembos-secrets";

    private LocalSetupSpec(SetupSpec spec, IReadOnlyList<LocalSecret> layout)
    {
        Spec = spec;
        Layout = layout;
    }

    public SetupSpec Spec { get; }

    public IReadOnlyList<LocalSecret> Layout { get; }

    /// <summary>
    /// The four key pairs: the chart's Secret, the chart's default subject, and the prefix of the two
    /// parameters holding its PEM halves.
    /// </summary>
    internal static IReadOnlyList<(string Secret, string Subject, string Prefix)> KeyPairs =>
    [
        ("lembos-identity-signing", "Lembos Identity Signing", "identity-signing"),
        ("lembos-identity-data-protection", "Lembos Data Protection", "identity-dataprotection"),
        ("lembos-orchestrator-data-protection", "Lembos Orchestrator Data Protection", "orchestrator-dataprotection"),
        ("lembos-portal-data-protection", "Lembos Portal Data Protection", "portal-dataprotection")
    ];

    internal static string CertificateParameter(string prefix) => $"{prefix}-certificate-pem";

    internal static string PrivateKeyParameter(string prefix) => $"{prefix}-private-key-pem";

    /// <summary>Every built-in service account. Each authenticates with a key pair that the setup tool mints.</summary>
    internal static IReadOnlyList<string> MachineAccounts =>
        [.. BuiltInServiceAccounts.All.Select(account => account.ClientId)];

    /// <summary>The chart key of an account's private key, and of the public half beside it.</summary>
    internal static string ClientKey(string clientId) => $"client-key-{clientId}";

    internal static string ClientPublicKey(string clientId) => $"client-public-key-{clientId}";

    internal static string PublicKeyParameter(string prefix) => $"{prefix}-public-key-pem";

    /// <summary>
    /// Temporal's mutual TLS: the frontend's certificate, the platform's client certificate, and the CA both chain
    /// to. Issued together, because the CA's key is not kept.
    /// </summary>
    internal static class Temporal
    {
        internal const string ServerSecret = "lembos-temporal-tls";
        internal const string ClientSecret = "lembos-temporal-client-tls";
        internal const string CaSecret = "lembos-temporal-ca";

        internal const string CaCertificate = "temporal-ca-certificate-pem";
        internal const string ServerCertificate = "temporal-server-certificate-pem";
        internal const string ServerPrivateKey = "temporal-server-private-key-pem";
        internal const string ClientCertificate = "temporal-client-certificate-pem";
        internal const string ClientPrivateKey = "temporal-client-private-key-pem";

        /// <summary>
        /// The names the frontend's certificate carries here: the container's own name, which Temporal's services
        /// and the web UI dial, and the loopback name that the services and this host dial through the published
        /// port.
        /// </summary>
        internal static readonly string[] Hosts = ["temporal", "localhost"];
    }

    public static LocalSetupSpec From(PlatformConfig options)
    {
        // Chart key, generator, and the parameter name the app host has always used — kept, so the values
        // already in a developer's user secrets are the ones found and kept.
        List<(string Key, Generator? Generate, string Parameter)> entries =
        [
            ("client-secret-orchestrator", Generator.Key256, "orchestrator-client-secret"),
            ("client-secret-portal", Generator.Key256, "portal-client-secret"),
            // Letters and digits: the UI sends it in Basic auth without form-encoding it, so a base64 '+' or '/'
            // reaches Identity, which decodes the header as RFC 6749 says, as a different secret.
            ("client-secret-temporal-ui", Generator.Token, "temporal-ui-client-secret"),
            ("identity-encryption-key", Generator.Key256, "identity-encryption-key"),
            ("identity-admin-password", Generator.Password, PlatformSecrets.AdminPassword),

            // Aspire's own names for its servers' passwords, which AddPostgres and AddRedis read.
            ("postgres-password", Generator.Token, "postgres-password"),
            ("redis-password", Generator.Token, "cache-password")
        ];

        // The providers issue these, so they are never generated: kept when `aspire secret set` put them there, and
        // reported by the contract's validator, which runs first, when it did not.
        entries.AddRange(PlatformSecrets.Issued(options).Select(secret => (secret.Name, (Generator?)null, secret.Name)));

        List<EntrySpec> platformEntries = [.. entries.Select(entry => new EntrySpec(entry.Key, Generate: entry.Generate))];
        List<LocalSecret> layout = [.. entries.Select(entry => new LocalSecret(PlatformSecret, Opaque, entry.Key, entry.Parameter))];

        // The machine accounts' key pairs: the private half is minted and goes to the Worker, the public half
        // is derived from it on every run and goes to the Identity Server, which therefore holds no secret
        // for them. The private key is listed first, which is what lets its public half be derived in the
        // same run.
        foreach (var account in MachineAccounts)
        {
            platformEntries.Add(new EntrySpec(ClientKey(account), Generate: Generator.RsaPrivateKey));
            platformEntries.Add(new EntrySpec(ClientPublicKey(account), PublicKeyOf: new SecretKeyRef(PlatformSecret, ClientKey(account))));
            layout.Add(new LocalSecret(PlatformSecret, Opaque, ClientKey(account), PrivateKeyParameter(account)));
            layout.Add(new LocalSecret(PlatformSecret, Opaque, ClientPublicKey(account), PublicKeyParameter(account)));
        }

        List<SecretSpec> secrets = [new(PlatformSecret, Opaque, Entries: platformEntries)];

        foreach (var (secret, subject, prefix) in KeyPairs)
        {
            secrets.Add(new SecretSpec(secret, Tls, KeyPair: new KeyPairSpec(subject)));
            layout.Add(new LocalSecret(secret, Tls, "tls.crt", CertificateParameter(prefix)));
            layout.Add(new LocalSecret(secret, Tls, "tls.key", PrivateKeyParameter(prefix)));
        }

        secrets.Add(new SecretSpec(Temporal.ServerSecret, Tls, LocalCa: new LocalCaSpec(
            Temporal.CaSecret, "Lembos Temporal CA", Temporal.Hosts,
            Client: new ClientCertificateSpec(Temporal.ClientSecret, "Lembos platform"))));

        // The CA's certificate is one parameter wherever the chart keeps a copy of it: in the CA's own Secret
        // and beside each certificate it signed.
        layout.AddRange(
        [
            new LocalSecret(Temporal.CaSecret, Opaque, "ca.crt", Temporal.CaCertificate),
            new LocalSecret(Temporal.ServerSecret, Tls, "tls.crt", Temporal.ServerCertificate),
            new LocalSecret(Temporal.ServerSecret, Tls, "tls.key", Temporal.ServerPrivateKey),
            new LocalSecret(Temporal.ServerSecret, Tls, "ca.crt", Temporal.CaCertificate),
            new LocalSecret(Temporal.ClientSecret, Tls, "tls.crt", Temporal.ClientCertificate),
            new LocalSecret(Temporal.ClientSecret, Tls, "tls.key", Temporal.ClientPrivateKey),
            new LocalSecret(Temporal.ClientSecret, Tls, "ca.crt", Temporal.CaCertificate)
        ]);

        return new LocalSetupSpec(new SetupSpec(secrets), layout);
    }
}
