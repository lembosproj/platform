using System.Text.Json;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Security;

namespace Lembos.Orchestrator.Application.Tests.Security;

/// <summary>
/// What a session carries for the credential a target names, and what a Kubernetes session says about verifying the
/// server it points at.
/// </summary>
/// <remarks>
/// The Worker writes <c>insecure-skip-tls-verify</c> into a kubeconfig only when the session carries the word
/// for it, and the word is decided here, where the target is known. These pin the two sides of that: a target
/// without a CA is refused unless it is an emulator, and an emulator is told so explicitly rather than left to
/// infer it from an absent CA.
/// </remarks>
[TestClass]
public class ExecutionTargetSessionBrokerTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();

    /// <summary>Round-trips material through JSON, so a test can store what the broker will read back.</summary>
    private sealed class Protector : ICredentialProtector
    {
        public ProtectedSecret Protect(CredentialMaterial material) =>
            new(JsonSerializer.Serialize(material), ICredentialProtector.Purpose, DateTimeOffset.UtcNow);

        public CredentialMaterial Unprotect(ProtectedSecret secret) =>
            JsonSerializer.Deserialize<CredentialMaterial>(secret.Ciphertext)!;
    }

    private static readonly Protector Protection = new();

    private static ExecutionTargetSessionBroker Broker(Google? google = null) =>
        new(new CredentialSecrets(Protection, new InstallationCredentialSecrets(new CredentialsConfig())),
            new GoogleTokens(new Clients(google ?? new Google()), new OwnGoogleIdentity(), TimeProvider.System),
            new AksAccess(new Clients(new Google())),
            TimeProvider.System);

    /// <summary>Google's token endpoints, answering every request with a token, and recording where each was sent.</summary>
    private sealed class Google : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"access_token":"gcp-token","expires_in":3599,"token_type":"Bearer"}""", System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class OwnGoogleIdentity : IGoogleIdentity
    {
        public Task<string> TokenAsync(CancellationToken ct) => Task.FromResult("orchestrator-token");
    }

    private static Credential Credential(CredentialIdentity identity, CredentialMaterial? material) =>
        Domain.Aggregates.Infrastructure.Credentials.Credential.Register(QualifiedName.In("platform", identity.Type.ToString().ToLowerInvariant()),
            identity,
            material is null ? null : Protection.Protect(material),
            OwnerId,
            description: null,
            createdById: null);

    private static Credential Token() =>
        Credential(new KubeTokenIdentity("https://k8s.example.test:6443"), new CredentialMaterial(Token: "sha256~secret"));

    private static ExecutionTarget Target(
        ExecutionTargetConnection connection,
        Credential credential) =>
        ExecutionTarget.Register(QualifiedName.In("platform", "cluster"),
            connection,
            credential, [OwnerId],
            OwnerId,
            null,
            null,
            stateStore: null,
            createdById: null);

    private static ExecutionTarget Cluster(Credential credential, string? certificateAuthority, string? endpointOverride = null) =>
        Target(
            new KubernetesClusterConnection(
                "https://cluster.invalid:6443", certificateAuthority, emulatorUrl: endpointOverride),
            credential);

    private static Task<Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets.ExecutionTargetSession> Issue(
        ExecutionTarget target, Credential credential) =>
        Broker().IssueAsync(target, parent: null, credential, TimeSpan.FromMinutes(15));

    // ── Google ──

    private const string ServiceAccount = "deploy@acme-sandbox.iam.gserviceaccount.com";

    private static string KeyFile()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);

        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account",
            ["client_email"] = ServiceAccount,
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem()
        });
    }

    // Why: a key is the account's for as long as it lives; a run is handed an hour's token minted from it, never the
    // key. An emulated project's token comes from its emulator, or a run would sign in to Google and build elsewhere.
    [TestMethod]
    public async Task AKey_IsHandedAsAnHoursToken_NeverTheKey_MintedAtTheProjectsEmulator()
    {
        // Given
        var google = new Google();
        var key = Credential(new GcpServiceAccountKeyIdentity(ServiceAccount), new CredentialMaterial(Token: KeyFile()));
        var target = Target(new GcpProjectConnection("acme-sandbox", emulatorUrl: "https://floci-gcp.acme.test:4588"), key);

        // When
        var session = await Broker(google).IssueAsync(target, parent: null, key, TimeSpan.FromMinutes(15));

        // Then
        var token = Assert.IsInstanceOfType<GcpTokenSession>(session);
        Assert.AreEqual("gcp-token", token.AccessToken);
        Assert.AreEqual(new GcpProjectPlace("acme-sandbox", "googleapis.com", "https://floci-gcp.acme.test:4588"), token.Project);
        Assert.AreEqual("floci-gcp.acme.test", google.Requests.Single().RequestUri!.Host);
        Assert.IsTrue(token.ExpiresAt <= DateTimeOffset.UtcNow.AddMinutes(15).AddSeconds(5), "no longer than asked for");
    }

    // Why: the worker's own identity is the worker's to use; the session names only the project it is for.
    [TestMethod]
    public async Task TheWorkersGoogleIdentity_HandsOverNothing_ButTheProject()
    {
        var ambient = Credential(new GcpAmbientIdentity(), material: null);
        var target = Target(new GcpProjectConnection("acme-sandbox"), ambient);

        var session = Assert.IsInstanceOfType<GcpAmbientSession>(await Issue(target, ambient));

        Assert.AreEqual(new GcpProjectPlace("acme-sandbox", "googleapis.com", null), session.Project);
    }

    // ── What each type of credential hands a run ──

    [TestMethod]
    public async Task AServiceAccountToken_IsHandedToTheRunWithTheServer()
    {
        var token = Token();

        var session = await Issue(Cluster(token, "YmFzZTY0"), token);

        var issued = Assert.IsInstanceOfType<KubeTokenSession>(session);
        Assert.AreEqual("sha256~secret", issued.Token);
        Assert.AreEqual("https://cluster.invalid:6443", issued.Host);
    }

    // Why: the certificate is the credential's identity and the key its secret; a session missing either is a
    // client the cluster refuses.
    [TestMethod]
    public async Task AClientCertificate_HandsOverTheCertificateAndItsKey()
    {
        var certificate = Credential(
            new KubeClientCertificateIdentity("-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----", "https://k8s.example.test:6443"),
            new CredentialMaterial(PrivateKey: "-----BEGIN PRIVATE KEY-----"));

        var session = await Issue(Cluster(certificate, "YmFzZTY0"), certificate);

        var issued = Assert.IsInstanceOfType<KubeClientCertificateSession>(session);
        Assert.Contains("BEGIN CERTIFICATE", issued.Certificate);
        Assert.Contains("BEGIN PRIVATE KEY", issued.Key);
    }

    [TestMethod]
    public async Task AnAccessKey_IsHandedOverAsItself()
    {
        var key = Credential(
            new AwsAccessKeyIdentity("AKIAEXAMPLE"),
            new CredentialMaterial(Token: "wJalrXUtnFEMI"));
        var account = Target(new AwsAccountConnection("000000000001"), key);

        var session = await Issue(account, key);

        var keys = Assert.IsInstanceOfType<AwsSession>(session).Keys!;
        Assert.AreEqual("AKIAEXAMPLE", keys.AccessKeyId);
        Assert.AreEqual("wJalrXUtnFEMI", keys.SecretAccessKey);
        Assert.IsNull(keys.SessionToken);
    }

    // Why: STS and the SDK's endpoints are the partition's own, so a GovCloud session that left its region to the
    // caller would be signed for the commercial one and refused.
    [TestMethod]
    public async Task AGovCloudSession_SaysItsPartitionsRegion()
    {
        var key = Credential(
            new AwsAccessKeyIdentity("AKIAGOVKEY", AwsPartition.AwsUsGov),
            new CredentialMaterial(Token: "wJalrXUtnFEMI"));
        var account = Target(new AwsAccountConnection("000000000001", AwsPartition.AwsUsGov), key);

        var session = await Issue(account, key);

        var aws = Assert.IsInstanceOfType<AwsSession>(session);
        Assert.AreEqual("us-gov-west-1", aws.DefaultRegion);
        Assert.IsNull(aws.EmulatorUrl);
    }

    // Why: the worker's own identity is the credential, so nothing is handed over — and saying so as an empty
    // session is what stops a caller reading the absence of keys as a failure.
    [TestMethod]
    public async Task TheAmbientIdentity_HandsOverNothing()
    {
        var ambient = Credential(new AwsAmbientIdentity(), material: null);
        var account = Target(new AwsAccountConnection("000000000001"), ambient);

        var session = await Issue(account, ambient);

        Assert.IsNull(Assert.IsInstanceOfType<AwsSession>(session).Keys);
    }

    // Why: an installation's declaration can give a credential another type after targets named it; the session
    // must not hand a target material in a shape its method does not take.
    [TestMethod]
    public async Task ACredentialThatNoLongerFitsTheTarget_IsRefused()
    {
        var token = Token();
        var target = Cluster(token, "YmFzZTY0");
        var kubeconfig = Credential(new KubeConfigIdentity(), new CredentialMaterial(Token: "apiVersion: v1"));

        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => Issue(target, kubeconfig));

        Assert.Contains("Name one that fits", refusal.Message);
    }

    // ── A credential's own check (ADR018) ──

    // Why: a token is checked at the cluster that issued it; with no CA of its own, the server's certificate is
    // verified against the public roots — said in so many words, never left to an absent field to mean "skip".
    [TestMethod]
    public async Task ATokenAlone_IsPresentedToItsOwnServer_VerifiedAgainstThePublicRoots()
    {
        var token = Token();

        var session = await Broker().IssueForCredentialAsync(token, TimeSpan.FromMinutes(15));

        var issued = Assert.IsInstanceOfType<KubeTokenSession>(session);
        Assert.AreEqual("https://k8s.example.test:6443", issued.Host);
        Assert.IsNull(issued.CertificateAuthority, "No CA: the public roots verify it.");
        Assert.IsFalse(issued.SkipsServerVerification);
    }

    [TestMethod]
    public async Task AnAccessKeyAlone_IsAskedAtItsEmulator()
    {
        var key = Credential(
            new AwsAccessKeyIdentity("floci", emulatorUrl: "https://floci.invalid:4566"), new CredentialMaterial(Token: "floci"));

        var session = await Broker().IssueForCredentialAsync(key, TimeSpan.FromMinutes(15));

        var aws = Assert.IsInstanceOfType<AwsSession>(session);
        Assert.AreEqual("floci", aws.Keys!.AccessKeyId);
        Assert.AreEqual("https://floci.invalid:4566", aws.EmulatorUrl);
    }

    // Why: a token belongs to one cluster, so a target naming it need not repeat where that is.
    [TestMethod]
    public async Task ATargetWithNoServerOfItsOwn_IsReachedAtItsCredentialsCluster()
    {
        var token = Credential(
            new KubeTokenIdentity("https://k8s.example.test:6443", "Q0E="), new CredentialMaterial(Token: "sha256~secret"));
        var target = Target(new KubernetesClusterConnection(), token);

        var session = await Issue(target, token);

        var issued = Assert.IsInstanceOfType<KubeTokenSession>(session);
        Assert.AreEqual("https://k8s.example.test:6443", issued.Host);
        Assert.AreEqual("Q0E=", issued.CertificateAuthority);
    }

    // ── Verifying the server ──

    // Why: the ordinary case. A registered cluster with its CA issues a session that verifies against it and
    // says nothing about skipping.
    [TestMethod]
    public async Task AClusterWithACertificateAuthority_IssuesItAndNoWordAboutSkipping()
    {
        var token = Token();

        var session = await Issue(Cluster(token, "YmFzZTY0"), token);

        var issued = Assert.IsInstanceOfType<KubeTokenSession>(session);
        Assert.AreEqual("YmFzZTY0", issued.CertificateAuthority);
        Assert.IsFalse(issued.SkipsServerVerification);
    }

    // Why: this used to issue a session with no CA, which the Worker turned into insecure-skip-tls-verify. A
    // cluster registered without its CA was reached by whatever answered for its address — and a rollout
    // landed wherever that was.
    [TestMethod]
    public async Task AClusterWithoutACertificateAuthority_IsRefused()
    {
        var token = Token();

        var refusal = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => Issue(Cluster(token, certificateAuthority: null), token));

        Assert.Contains("certificate authority", refusal.Message);
        Assert.Contains("platform/cluster", refusal.Message);
    }

    // Why: an emulator presents a certificate nothing has signed, and is the one thing reached unverified. It
    // is told so in as many words, so the Worker never has to guess from an absent CA.
    [TestMethod]
    public async Task AnEmulatedClusterWithoutACertificateAuthority_IsToldToSkipVerification()
    {
        var token = Token();

        var session = await Issue(
            Cluster(token, certificateAuthority: null, endpointOverride: "https://floci.invalid:4566/"), token);

        var issued = Assert.IsInstanceOfType<KubeTokenSession>(session);
        Assert.IsTrue(issued.SkipsServerVerification);
        Assert.IsNull(issued.CertificateAuthority);
    }

    // Why: an emulator that does publish a CA is verified against it; being emulated is not a reason to skip.
    [TestMethod]
    public async Task AnEmulatedClusterWithACertificateAuthority_VerifiesAgainstIt()
    {
        var token = Token();

        var session = await Issue(Cluster(token, "YmFzZTY0", endpointOverride: "https://floci.invalid:4566/"), token);

        var issued = Assert.IsInstanceOfType<KubeTokenSession>(session);
        Assert.AreEqual("YmFzZTY0", issued.CertificateAuthority);
        Assert.IsFalse(issued.SkipsServerVerification);
    }

    // Why: a whole kubeconfig carries its own trust, so the connection's CA is nobody's business here.
    [TestMethod]
    public async Task AWholeKubeConfig_NeedsNoCertificateAuthorityFromTheConnection()
    {
        var kubeconfig = Credential(new KubeConfigIdentity(), new CredentialMaterial(Token: "apiVersion: v1\nkind: Config\n"));
        var target = Target(
            new KubernetesClusterConnection("https://cluster.invalid:6443"),
            kubeconfig);

        var session = await Issue(target, kubeconfig);

        Assert.Contains("kind: Config", Assert.IsInstanceOfType<KubeconfigSession>(session).Kubeconfig);
    }

    // ── An AKS cluster's admin credential ──

    private static string Base64(string text) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text));

    // Why: the Worker writes the certificate into a kubeconfig as base64 of its PEM. Handed the kubeconfig's base64
    // as it is, the Worker would encode it twice and the cluster would refuse a certificate it cannot read.
    [TestMethod]
    public void AnAdminKubeconfig_GivesItsClientCertificateAsPem_AndTheClustersCa()
    {
        var kubeconfig = $"""
            apiVersion: v1
            kind: Config
            clusters:
            - name: northwind-azure
              cluster:
                certificate-authority-data: Q0E=
                server: https://northwind-azure.hcp.westeurope.azmk8s.io:443
            users:
            - name: clusterAdmin_northwind-azure_northwind-azure
              user:
                client-certificate-data: {Base64("-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----\n")}
                client-key-data: {Base64("-----BEGIN RSA PRIVATE KEY-----\nMIIE\n-----END RSA PRIVATE KEY-----\n")}
                token: admin-token
            """;

        var credential = AksAccess.Read(kubeconfig, "northwind-azure");

        Assert.StartsWith("-----BEGIN CERTIFICATE-----", credential.Certificate);
        Assert.StartsWith("-----BEGIN RSA PRIVATE KEY-----", credential.Key);
        Assert.IsNull(credential.Token);
        Assert.AreEqual("Q0E=", credential.CertificateAuthority);
    }

    [TestMethod]
    public void AnAdminKubeconfigWithATokenAlone_GivesTheToken()
    {
        const string kubeconfig = """
            clusters:
            - cluster:
                server: https://127.0.0.1:6443
            users:
            - user:
                token: admin-token
            """;

        var credential = AksAccess.Read(kubeconfig, "northwind-azure");

        Assert.AreEqual("admin-token", credential.Token);
        Assert.IsNull(credential.Certificate);
        Assert.IsNull(credential.CertificateAuthority);
    }

    // Why: a cluster with Entra sign-in gives a kubeconfig that runs kubelogin. Read as no credential at all, it would
    // reach the Worker as an empty session and fail there, far from the method that should be changed.
    [TestMethod]
    public void AnAdminKubeconfigWithoutACredential_IsRefused_NamingTheEntraExchange()
    {
        const string kubeconfig = """
            users:
            - user:
                exec:
                  command: kubelogin
            """;

        var error = Assert.ThrowsExactly<CredentialRefusedException>(() => AksAccess.Read(kubeconfig, "northwind-azure"));

        Assert.AreEqual(VerificationStatus.Misconfigured, error.Status);
        Assert.Contains("AksEntraTokenExchange", error.Message);
    }
}
