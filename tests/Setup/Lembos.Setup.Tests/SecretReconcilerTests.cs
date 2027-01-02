using System.Security.Cryptography.X509Certificates;

namespace Lembos.Setup.Tests;

[TestClass]
public class SecretReconcilerTests
{
    private sealed class InMemoryStore : ISecretStore
    {
        public Dictionary<string, StoredSecret> Secrets { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, IReadOnlyDictionary<string, string>> Labels { get; } = new(StringComparer.Ordinal);

        public Task<StoredSecret?> GetAsync(string name, CancellationToken cancellationToken) =>
            Task.FromResult(Secrets.GetValueOrDefault(name));

        public Task CreateAsync(
            string name,
            string type,
            IReadOnlyDictionary<string, string> data,
            IReadOnlyDictionary<string, string> labels,
            CancellationToken cancellationToken)
        {
            Secrets.Add(name, new StoredSecret(type, new Dictionary<string, string>(data)));
            Labels[name] = labels;
            return Task.CompletedTask;
        }

        public Task MergeAsync(string name, IReadOnlyDictionary<string, string> data, CancellationToken cancellationToken)
        {
            var merged = new Dictionary<string, string>(Secrets[name].Data);

            foreach (var (key, value) in data)
                merged[key] = value;

            Secrets[name] = Secrets[name] with { Data = merged };
            return Task.CompletedTask;
        }

        public void Seed(string name, string type, params (string Key, string Value)[] data) =>
            Secrets[name] = new StoredSecret(type, data.ToDictionary(entry => entry.Key, entry => entry.Value));
    }

    private static SetupSpec Spec(params SecretSpec[] secrets) =>
        new(secrets, new Dictionary<string, string> { ["app.kubernetes.io/managed-by"] = "lembos-setup" });

    private static SecretSpec Platform(params EntrySpec[] entries) => new("lembos-secrets", "Opaque", Entries: entries);

    [TestMethod]
    public async Task AMissingSecretIsCreatedWithEveryKeyGenerated()
    {
        // Given
        var store = new InMemoryStore();

        // When
        var outcomes = await new SecretReconciler(store).ApplyAsync(
            Spec(Platform(
                new EntrySpec("client-secret-portal", Generate: Generator.Key256),
                new EntrySpec("postgres-password", Generate: Generator.Token))),
            CancellationToken.None);

        // Then
        var secret = store.Secrets["lembos-secrets"];
        Assert.AreEqual("created", outcomes.Single().Action);
        Assert.HasCount(32, Convert.FromBase64String(secret.Data["client-secret-portal"]));
        Assert.HasCount(32, secret.Data["postgres-password"]);
        Assert.AreEqual("lembos-setup", store.Labels["lembos-secrets"]["app.kubernetes.io/managed-by"]);
    }

    // Why: THE rule. A sync that regenerated an existing key would sign everybody out and make every stored
    // credential unreadable — the failure this tool exists to prevent.
    [TestMethod]
    public async Task AnExistingValueIsKeptRatherThanRegenerated()
    {
        // Given
        var store = new InMemoryStore();
        store.Seed("lembos-secrets", "Opaque", ("identity-encryption-key", "kept"));

        // When
        var outcomes = await new SecretReconciler(store).ApplyAsync(
            Spec(Platform(new EntrySpec("identity-encryption-key", Generate: Generator.Key256))),
            CancellationToken.None);

        // Then
        Assert.AreEqual("kept", store.Secrets["lembos-secrets"].Data["identity-encryption-key"]);
        Assert.AreEqual("unchanged", outcomes.Single().Action);
    }

    [TestMethod]
    public async Task AGivenValueReplacesTheStoredOne()
    {
        // Given
        var store = new InMemoryStore();
        store.Seed("lembos-secrets", "Opaque", ("identity-admin-password", "old"));

        // When
        await new SecretReconciler(store).ApplyAsync(
            Spec(Platform(new EntrySpec("identity-admin-password", Value: "Given-in-values-1", Generate: Generator.Password))),
            CancellationToken.None);

        // Then
        Assert.AreEqual("Given-in-values-1", store.Secrets["lembos-secrets"].Data["identity-admin-password"]);
    }

    // Why: a key added by hand — or by an earlier chart version — would vanish if the run replaced the whole
    // Secret rather than adding to it.
    [TestMethod]
    public async Task KeysTheSpecDoesNotMentionAreLeftAlone()
    {
        // Given
        var store = new InMemoryStore();
        store.Seed("lembos-secrets", "Opaque", ("added-by-hand", "x"));

        // When
        await new SecretReconciler(store).ApplyAsync(
            Spec(Platform(new EntrySpec("redis-password", Generate: Generator.Token))),
            CancellationToken.None);

        // Then
        var data = store.Secrets["lembos-secrets"].Data;
        Assert.AreEqual("x", data["added-by-hand"]);
        Assert.IsTrue(data.ContainsKey("redis-password"));
    }

    // Why: the CloudNativePG owner's password and the services' database password are one credential in two
    // shapes; if the copy kept its own value they would stop matching after a rotation.
    [TestMethod]
    public async Task ACopyFollowsItsSource()
    {
        // Given
        var store = new InMemoryStore();
        store.Seed("lembos-postgresql-app", "kubernetes.io/basic-auth", ("username", "lembos"), ("password", "stale"));

        // When
        await new SecretReconciler(store).ApplyAsync(
            Spec(
                Platform(new EntrySpec("postgres-password", Value: "current")),
                new SecretSpec("lembos-postgresql-app", "kubernetes.io/basic-auth", Entries:
                [
                    new EntrySpec("username", Value: "lembos"),
                    new EntrySpec("password", CopyFrom: new SecretKeyRef("lembos-secrets", "postgres-password"))
                ])),
            CancellationToken.None);

        // Then
        Assert.AreEqual("current", store.Secrets["lembos-postgresql-app"].Data["password"]);
    }

    [TestMethod]
    public async Task AKeyPairIsGeneratedOnceAndThenKept()
    {
        // Given
        var store = new InMemoryStore();
        var spec = Spec(new SecretSpec("lembos-identity-signing", "kubernetes.io/tls",
            KeyPair: new KeyPairSpec("Lembos Identity Signing")));

        // When
        await new SecretReconciler(store).ApplyAsync(spec, CancellationToken.None);
        var first = store.Secrets["lembos-identity-signing"].Data["tls.key"];
        await new SecretReconciler(store).ApplyAsync(spec, CancellationToken.None);

        // Then
        Assert.AreEqual(first, store.Secrets["lembos-identity-signing"].Data["tls.key"]);
        Assert.StartsWith("-----BEGIN PRIVATE KEY-----", first);
    }

    [TestMethod]
    public async Task TheLocalCaWritesItsCertificateToItsOwnSecret()
    {
        // Given
        var store = new InMemoryStore();

        // When
        await new SecretReconciler(store).ApplyAsync(
            Spec(new SecretSpec("lembos-ingress-tls", "kubernetes.io/tls",
                LocalCa: new LocalCaSpec("lembos-ingress-ca", "Lembos local CA", ["*.lembos.localhost"]))),
            CancellationToken.None);

        // Then
        var ca = store.Secrets["lembos-ingress-ca"].Data;
        Assert.AreSequenceEqual(["ca.crt"], ca.Keys.ToList());
        Assert.AreEqual(ca["ca.crt"], store.Secrets["lembos-ingress-tls"].Data["ca.crt"]);
    }

    // Why: an upgrade that adds a service adds its names, and a certificate kept without them is one every caller of
    // that service refuses. The services roll one at a time, so the CA they trusted before stays trusted beside the
    // new one.
    [TestMethod]
    public async Task ACertificateWithoutANameItNowNeeds_IsIssuedAgain_AndTheOldCaStaysTrusted()
    {
        // Given
        var store = new InMemoryStore();
        await new SecretReconciler(store).ApplyAsync(Services("lembos-portal"), CancellationToken.None);
        var before = store.Secrets["lembos-service-tls"].Data;

        // When
        await new SecretReconciler(store).ApplyAsync(Services("lembos-portal", "lembos-mcp"), CancellationToken.None);

        // Then
        var after = store.Secrets["lembos-service-tls"].Data;
        Assert.IsTrue(SecretMaterial.Names(after["tls.crt"], ["lembos-portal", "lembos-mcp"]));
        Assert.AreEqual(after["ca.crt"], store.Secrets["lembos-service-ca"].Data["ca.crt"]);

        var trusted = new X509Certificate2Collection();
        trusted.ImportFromPem(after["ca.crt"]);
        Assert.HasCount(2, trusted);
        Assert.AreNotEqual(trusted[0].Subject, trusted[1].Subject);
        AssertVerifies(after["tls.crt"], trusted);
        AssertVerifies(before["tls.crt"], trusted);

        // When another name is added, only the CA before this one is kept beside it
        await new SecretReconciler(store).ApplyAsync(Services("lembos-portal", "lembos-mcp", "lembos-cli"), CancellationToken.None);

        // Then
        var latest = new X509Certificate2Collection();
        latest.ImportFromPem(store.Secrets["lembos-service-ca"].Data["ca.crt"]);
        Assert.HasCount(2, latest);
        AssertVerifies(after["tls.crt"], latest);
    }

    // Why: a reissue replaces the CA people trusted in their browsers, so a name already covered, by a wildcard or
    // because one was removed, must not cause one.
    [TestMethod]
    [DataRow("portal.lembos.localhost")]
    [DataRow("*.lembos.localhost")]
    public async Task ACertificateThatCoversEveryName_IsKept(string host)
    {
        // Given
        var store = new InMemoryStore();
        await new SecretReconciler(store).ApplyAsync(
            Services("*.lembos.localhost", "tools.example.org"), CancellationToken.None);
        var before = store.Secrets["lembos-service-tls"].Data;

        // When
        await new SecretReconciler(store).ApplyAsync(Services(host), CancellationToken.None);

        // Then
        Assert.AreEqual(before["tls.crt"], store.Secrets["lembos-service-tls"].Data["tls.crt"]);
        Assert.AreEqual(before["ca.crt"], store.Secrets["lembos-service-ca"].Data["ca.crt"]);
    }

    // Why: a wildcard stands for one label. Counted as covering more, the certificate would be kept and refused.
    [TestMethod]
    public void AWildcard_CoversOneLabelOnly()
    {
        var (_, server) = SecretMaterial.IssuedByLocalCa("Lembos local CA", ["*.lembos.localhost"], validityDays: 1);

        Assert.IsTrue(SecretMaterial.Names(server.Certificate, ["MCP.lembos.localhost"]));
        Assert.IsFalse(SecretMaterial.Names(server.Certificate, ["a.mcp.lembos.localhost"]));
        Assert.IsFalse(SecretMaterial.Names(server.Certificate, ["lembos.localhost"]));
    }

    private static SetupSpec Services(params string[] hosts) =>
        Spec(new SecretSpec("lembos-service-tls", "kubernetes.io/tls",
            LocalCa: new LocalCaSpec("lembos-service-ca", "Lembos services CA", hosts)));

    private static void AssertVerifies(string certificatePem, X509Certificate2Collection trusted)
    {
        using var certificate = X509Certificate2.CreateFromPem(certificatePem);
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(trusted);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;

        Assert.IsTrue(chain.Build(certificate));
    }

    // Why: the CA's key is not kept, so a client certificate made in a later run would chain to nothing the
    // server trusts. The three are made together, kept together, and remade together when any is missing.
    [TestMethod]
    public async Task AClientCertificate_IsIssuedKeptAndRemadeWithItsServer()
    {
        // Given
        var store = new InMemoryStore();
        var spec = Spec(new SecretSpec("lembos-temporal-tls", "kubernetes.io/tls",
            LocalCa: new LocalCaSpec("lembos-temporal-ca", "Lembos Temporal CA", ["lembos-temporal"],
                Client: new ClientCertificateSpec("lembos-temporal-client-tls", "Lembos platform"))));

        // When
        await new SecretReconciler(store).ApplyAsync(spec, CancellationToken.None);
        var firstClient = store.Secrets["lembos-temporal-client-tls"].Data["tls.crt"];
        await new SecretReconciler(store).ApplyAsync(spec, CancellationToken.None);

        // Then
        var ca = store.Secrets["lembos-temporal-ca"].Data["ca.crt"];
        Assert.AreEqual("kubernetes.io/tls", store.Secrets["lembos-temporal-client-tls"].Type);
        Assert.AreEqual(ca, store.Secrets["lembos-temporal-client-tls"].Data["ca.crt"]);
        Assert.AreEqual(firstClient, store.Secrets["lembos-temporal-client-tls"].Data["tls.crt"]);

        // When the server gains a name, the set is kept: a running Temporal would refuse a client certificate from a new CA
        var renamed = Spec(new SecretSpec("lembos-temporal-tls", "kubernetes.io/tls",
            LocalCa: new LocalCaSpec("lembos-temporal-ca", "Lembos Temporal CA", ["lembos-temporal", "temporal.example.org"],
                Client: new ClientCertificateSpec("lembos-temporal-client-tls", "Lembos platform"))));
        await new SecretReconciler(store).ApplyAsync(renamed, CancellationToken.None);
        Assert.AreEqual(firstClient, store.Secrets["lembos-temporal-client-tls"].Data["tls.crt"]);

        // When the client certificate is lost
        store.Secrets.Remove("lembos-temporal-client-tls");
        await new SecretReconciler(store).ApplyAsync(spec, CancellationToken.None);

        // Then the whole set is new, and still one set
        var remadeCa = store.Secrets["lembos-temporal-ca"].Data["ca.crt"];
        Assert.AreNotEqual(ca, remadeCa);
        Assert.AreEqual(remadeCa, store.Secrets["lembos-temporal-tls"].Data["ca.crt"]);
        Assert.AreEqual(remadeCa, store.Secrets["lembos-temporal-client-tls"].Data["ca.crt"]);
    }

    // Why: HAProxy reads a certificate and its key from one file. A bundle that drifted from the pair beside it
    // would be a server presenting a certificate nobody issued for it.
    [TestMethod]
    public async Task ABundle_IsTheCertificateFollowedByItsKey()
    {
        var store = new InMemoryStore();

        await new SecretReconciler(store).ApplyAsync(
            Spec(new SecretSpec("lembos-redis-tls", "kubernetes.io/tls",
                LocalCa: new LocalCaSpec("lembos-redis-ca", "Lembos Redis CA", ["lembos-redis-ha-haproxy"], Bundle: true))),
            CancellationToken.None);

        var data = store.Secrets["lembos-redis-tls"].Data;
        Assert.AreEqual(data["tls.crt"].TrimEnd() + "\n" + data["tls.key"].TrimEnd() + "\n", data["tls.pem"]);
    }

    // Why: a Secret's type cannot change in place; replacing it would mean deleting something another
    // release, or a person, may depend on.
    [TestMethod]
    public async Task AnExistingSecretOfAnotherTypeIsRefusedRatherThanReplaced()
    {
        var store = new InMemoryStore();
        store.Seed("lembos-identity-signing", "Opaque", ("tls.key", "x"));

        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            new SecretReconciler(store).ApplyAsync(
                Spec(new SecretSpec("lembos-identity-signing", "kubernetes.io/tls",
                    KeyPair: new KeyPairSpec("Lembos Identity Signing"))),
                CancellationToken.None));

        Assert.Contains("kubernetes.io/tls", refused.Message);
    }

    // Why: GitHub issues these; generating one would produce a credential that authenticates nowhere.
    [TestMethod]
    public async Task AValueWithNoGeneratorMustBeGiven()
    {
        var store = new InMemoryStore();

        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            new SecretReconciler(store).ApplyAsync(Spec(Platform(new EntrySpec("github-client-secret"))), CancellationToken.None));

        Assert.Contains("github-client-secret", refused.Message);
    }

    [TestMethod]
    public void TheSpecTheChartRendersParses()
    {
        var spec = SetupSpec.Parse("""
            {
              "labels": { "app.kubernetes.io/instance": "lembos" },
              "secrets": [
                { "name": "lembos-secrets", "type": "Opaque", "entries": [
                    { "key": "client-secret-portal", "generate": "key256" },
                    { "key": "identity-admin-password", "value": "", "generate": "password" } ] },
                { "name": "lembos-identity-signing", "type": "kubernetes.io/tls",
                  "keyPair": { "subject": "Lembos Identity Signing", "validityDays": 3650, "certificate": "", "privateKey": "" } },
                { "name": "lembos-ingress-tls", "type": "kubernetes.io/tls",
                  "localCa": { "caSecret": "lembos-ingress-ca", "caSubject": "Lembos local CA", "hosts": ["*.x"], "validityDays": 825 } },
                { "name": "lembos-temporal-tls", "type": "kubernetes.io/tls",
                  "localCa": { "caSecret": "lembos-temporal-ca", "caSubject": "Lembos Temporal CA", "hosts": ["lembos-temporal"],
                               "validityDays": 825, "client": { "secret": "lembos-temporal-client-tls", "subject": "Lembos platform" } } },
                { "name": "lembos-redis-tls", "type": "kubernetes.io/tls",
                  "localCa": { "caSecret": "lembos-redis-ca", "caSubject": "Lembos Redis CA", "hosts": ["lembos-redis-ha-haproxy"],
                               "validityDays": 825, "bundle": true } }
              ]
            }
            """);

        Assert.HasCount(5, spec.Secrets);
        Assert.AreEqual(Generator.Password, spec.Secrets[0].Entries![1].Generate);
        Assert.AreEqual("lembos-temporal-client-tls", spec.Secrets[3].LocalCa!.Client!.Secret);
        Assert.IsTrue(spec.Secrets[4].LocalCa!.Bundle);
    }

    // Why: a machine client's public key is what Identity verifies its assertions with, and a public key
    // that stopped matching the private one would be a client nothing can authenticate as. So the public
    // half is derived from the private key on every run — minted once, kept, and followed.
    [TestMethod]
    public async Task APublicKeyEntry_IsDerivedFromItsPrivateKey_OnEveryRun()
    {
        // Given
        var store = new InMemoryStore();
        var spec = Spec(Platform(
            new EntrySpec("client-key-execution-agent", Generate: Generator.RsaPrivateKey),
            new EntrySpec("client-public-key-execution-agent", PublicKeyOf: new SecretKeyRef("lembos-secrets", "client-key-execution-agent"))));

        // When
        await new SecretReconciler(store).ApplyAsync(spec, CancellationToken.None);
        var first = store.Secrets["lembos-secrets"].Data;
        await new SecretReconciler(store).ApplyAsync(spec, CancellationToken.None);
        var second = store.Secrets["lembos-secrets"].Data;

        // Then
        Assert.AreEqual(first["client-key-execution-agent"], second["client-key-execution-agent"], "the private key is kept");
        Assert.AreEqual(SecretMaterial.PublicKeyOf(first["client-key-execution-agent"]), second["client-public-key-execution-agent"]);
        Assert.StartsWith("-----BEGIN PUBLIC KEY-----", second["client-public-key-execution-agent"]);
    }

    // Why: a public half listed before its private key has nothing to derive from, and silently writing an
    // empty value would register a client with no key.
    [TestMethod]
    public async Task APublicKeyEntry_BeforeItsPrivateKey_IsRefused()
    {
        // Given
        var store = new InMemoryStore();
        var spec = Spec(Platform(
            new EntrySpec("client-public-key-execution-agent", PublicKeyOf: new SecretKeyRef("lembos-secrets", "client-key-execution-agent")),
            new EntrySpec("client-key-execution-agent", Generate: Generator.RsaPrivateKey)));

        // When / Then
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => new SecretReconciler(store).ApplyAsync(spec, CancellationToken.None));
    }
}
