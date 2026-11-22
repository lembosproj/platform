using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Security;

namespace Lembos.Orchestrator.Application.Tests.Security;

/// <summary>
/// A GitHub App's private key never leaves the Orchestrator: each fetch is given a token minted for one repository,
/// through whichever installation the repository's owner has. These pin that exchange against a stand-in GitHub.
/// </summary>
[TestClass]
public class CredentialBrokerTests
{
    private static readonly string PrivateKey = RSA.Create(2048).ExportRSAPrivateKeyPem();

    private sealed class Protector : ICredentialProtector
    {
        public ProtectedSecret Protect(CredentialMaterial material) =>
            new(JsonSerializer.Serialize(material), ICredentialProtector.Purpose, DateTimeOffset.UtcNow);

        public CredentialMaterial Unprotect(ProtectedSecret secret) =>
            JsonSerializer.Deserialize<CredentialMaterial>(secret.Ciphertext)!;
    }

    private sealed class GitHub(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request, request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
            return answer(request);
        }
    }

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static readonly Protector Material = new();

    /// <summary>Google, never asked by a test about another issuer.</summary>
    private static readonly GoogleTokens NoGoogle = new(
        new Clients(new GitHub(_ => throw new InvalidOperationException("Google is not asked here."))), new OwnGoogleIdentity(),
        TimeProvider.System);

    /// <summary>The Orchestrator's own Google identity, as a token it is issued.</summary>
    private sealed class OwnGoogleIdentity : IGoogleIdentity
    {
        public const string Token = "orchestrator-token";

        public Task<string> TokenAsync(CancellationToken ct) => Task.FromResult(Token);
    }

    private static Credential App(string? privateKey = null)
    {
        var app = Credential.Register(
            QualifiedName.In("platform", "github-app"), new GitHubAppIdentity("42"),
            Material.Protect(new CredentialMaterial(PrivateKey: privateKey ?? PrivateKey)), Guid.CreateVersion7(), null, null);
        app.ReplaceSourceAccess(
            BlueprintArtifactSourceType.Git, ["https://github.com/acme", "https://github.com/acme-labs"], null);
        return app;
    }

    /// <summary>Issues for <paramref name="address"/> as an app installed across two organisations.</summary>
    private static Task<CredentialAccess> IssueAsApp(CredentialBroker broker, string address) =>
        broker.IssueForSourceAsync(App(), BlueprintArtifactSourceType.Git, address);

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    // Why: the token is what reaches the worker, so its scope is the blast radius of a leaked one. Narrowed to the
    // repository being fetched and to reading it, it can open nothing else the app can.
    [TestMethod]
    public async Task AnAppCredential_IsExchangedForATokenScopedToTheOneRepository()
    {
        // Given
        var github = new GitHub(request => request.RequestUri!.AbsolutePath switch
        {
            "/repos/acme-labs/charts/installation" => Json(new { id = 7 }),
            "/app/installations/7/access_tokens" => Json(new { token = "ghs_minted", expires_at = "2030-01-01T00:00:00Z" }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var broker = new CredentialBroker(new CredentialSecrets(Material, new InstallationCredentialSecrets(new CredentialsConfig())), new Clients(github), NoGoogle, TimeProvider.System);

        // When
        var access = await IssueAsApp(broker, "https://github.com/acme-labs/charts");

        // Then
        var token = Assert.IsInstanceOfType<TokenAccess>(access);
        Assert.AreEqual("x-access-token", token.Username);
        Assert.AreEqual("ghs_minted", token.Token);

        var (lookup, _) = github.Requests[0];
        Assert.AreEqual("Bearer", lookup.Headers.Authorization!.Scheme);
        AssertSignedBy(lookup.Headers.Authorization.Parameter!, issuer: "42");

        var (_, body) = github.Requests[1];
        Assert.Contains("\"repositories\":[\"charts\"]", body!);
        Assert.Contains("\"contents\":\"read\"", body!);
    }

    // ── Its own check (ADR018) ──

    // Why: the app's signed token would let whoever held it mint a token for every installation, so the app is asked who
    // it is here, where the key is, and only the answer leaves.
    [TestMethod]
    public async Task AnApp_IsAskedWhoItIs_HereAndNotHandedOut()
    {
        var github = new GitHub(request => request.RequestUri!.AbsolutePath == "/app"
            ? Json(new { slug = "lembos-acme" })
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var broker = new CredentialBroker(new CredentialSecrets(Material, new InstallationCredentialSecrets(new CredentialsConfig())), new Clients(github), NoGoogle, TimeProvider.System);

        var probe = await broker.IssueForIdentityCheckAsync(App());

        var answered = Assert.IsInstanceOfType<AnsweredIdentityProbe>(probe);
        Assert.AreEqual("Reachable", answered.Status);
        Assert.AreEqual("lembos-acme", answered.AuthenticatedAs);
        AssertSignedBy(github.Requests.Single().Request.Headers.Authorization!.Parameter!, issuer: "42");
    }

    [TestMethod]
    public async Task AnAppGitHubRefuses_IsAnsweredUnauthorized()
    {
        var github = new GitHub(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var broker = new CredentialBroker(new CredentialSecrets(Material, new InstallationCredentialSecrets(new CredentialsConfig())), new Clients(github), NoGoogle, TimeProvider.System);

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(() => broker.IssueForIdentityCheckAsync(App()));

        Assert.AreEqual(VerificationStatus.Unauthorized, refused.Status);
    }

    // Why: a token is presented to the host that issued it, and only there — the address is the credential's, never the
    // caller's.
    [TestMethod]
    public async Task AToken_IsHandedOutForItsOwnHost()
    {
        var token = Credential.Register(
            QualifiedName.In("platform", "token"), new HttpsTokenIdentity("x-access-token", "https://gitlab.example.test"),
            Material.Protect(new CredentialMaterial(Token: "glpat")), Guid.CreateVersion7(), null, null);
        var broker = new CredentialBroker(new CredentialSecrets(Material, new InstallationCredentialSecrets(new CredentialsConfig())), new Clients(new GitHub(_ => throw new InvalidOperationException("Nothing is asked here."))), NoGoogle, TimeProvider.System);

        var probe = await broker.IssueForIdentityCheckAsync(token);

        Assert.AreEqual("https://gitlab.example.test", probe.Issuer);
        Assert.AreEqual("glpat", Assert.IsInstanceOfType<TokenAccess>(Assert.IsInstanceOfType<AccessIdentityProbe>(probe).Access).Token);
    }

    [TestMethod]
    public async Task AnOwnerTheAppIsNotInstalledFor_IsRefusedAsUnauthorized()
    {
        var github = new GitHub(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var broker = new CredentialBroker(new CredentialSecrets(Material, new InstallationCredentialSecrets(new CredentialsConfig())), new Clients(github), NoGoogle, TimeProvider.System);

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(
            () => IssueAsApp(broker, "https://github.com/acme/infra"));

        Assert.AreEqual(VerificationStatus.Unauthorized, refused.Status);
        Assert.Contains("not installed for 'acme'", refused.Message);
    }

    // Why: a prefix naming an organisation has no repository to look the installation up by, so the organisation's
    // own installation is asked for — what lets a credential with no blueprint under it yet still be checked.
    [TestMethod]
    public async Task AnOrganisationsAddress_IsLookedUpAsAnOrganisation()
    {
        var github = new GitHub(request => request.RequestUri!.AbsolutePath switch
        {
            "/orgs/acme/installation" => Json(new { id = 9 }),
            "/app/installations/9/access_tokens" => Json(new { token = "ghs_org", expires_at = "2030-01-01T00:00:00Z" }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var access = await IssueAsApp(new CredentialBroker(new CredentialSecrets(Material, new InstallationCredentialSecrets(new CredentialsConfig())), new Clients(github), NoGoogle, TimeProvider.System), "https://github.com/acme");

        Assert.AreEqual("ghs_org", Assert.IsInstanceOfType<TokenAccess>(access).Token);
        Assert.DoesNotContain("repositories", github.Requests[1].Body!);
    }

    // Why: GitHub has answered a repository-scoped token request with a bare 500 for a repository the installation
    // reaches. A token wider in which repositories — never in what it may do — keeps the fetch working.
    [TestMethod]
    public async Task AScopedRequestGitHubFailsOn_FallsBackToAReadOnlyInstallationToken()
    {
        var github = new GitHub(request => request.RequestUri!.AbsolutePath switch
        {
            "/repos/acme/infra/installation" => Json(new { id = 7 }),
            "/app/installations/7/access_tokens" when request.Content!.ReadAsStringAsync().Result.Contains("repositories")
                => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            "/app/installations/7/access_tokens" => Json(new { token = "ghs_wide", expires_at = "2030-01-01T00:00:00Z" }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });

        var access = await IssueAsApp(new CredentialBroker(new CredentialSecrets(Material, new InstallationCredentialSecrets(new CredentialsConfig())), new Clients(github), NoGoogle, TimeProvider.System), "https://github.com/acme/infra");

        Assert.AreEqual("ghs_wide", Assert.IsInstanceOfType<TokenAccess>(access).Token);
        Assert.Contains("\"contents\":\"read\"", github.Requests[2].Body!);
    }

    // Why: a chunked body is what .NET sends for streamed JSON, and the scoped requests that failed were sent that
    // way. A length is what every GitHub client sends.
    [TestMethod]
    public async Task ATokenRequest_IsSentWithALength()
    {
        var github = new GitHub(request => request.RequestUri!.AbsolutePath switch
        {
            "/repos/acme/infra/installation" => Json(new { id = 7 }),
            _ => Json(new { token = "ghs", expires_at = "2030-01-01T00:00:00Z" })
        });

        await IssueAsApp(new CredentialBroker(new CredentialSecrets(Material, new InstallationCredentialSecrets(new CredentialsConfig())), new Clients(github), NoGoogle, TimeProvider.System), "https://github.com/acme/infra");

        Assert.IsNotNull(github.Requests[1].Request.Content!.Headers.ContentLength);
    }

    // Why: the broker is where the secret is read, so it asks again whether the credential allows the use — a caller
    // that skipped choosing the credential must still not get one for sources it does not open.
    [TestMethod]
    public async Task ACredentialThatDoesNotOpenTheSource_IsRefusedBeforeItsSecretIsRead()
    {
        var github = new GitHub(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var broker = new CredentialBroker(new CredentialSecrets(Material, new InstallationCredentialSecrets(new CredentialsConfig())), new Clients(github), NoGoogle, TimeProvider.System);

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(
            () => broker.IssueForSourceAsync(App(), BlueprintArtifactSourceType.Oci, "ghcr.io/acme/postgres"));

        Assert.Contains("does not open", refused.Message);
        Assert.IsEmpty(github.Requests);
    }

    // Why: a key that lost its last dash on the way into a secret looks like any other PEM key, and .NET's own message
    // suggests a file path was given — sending whoever reads the check after the wrong mistake.
    [TestMethod]
    public async Task AKeyCutShort_IsMisconfigured_AndSaysSo()
    {
        var github = new GitHub(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var broker = new CredentialBroker(new CredentialSecrets(Material, new InstallationCredentialSecrets(new CredentialsConfig())), new Clients(github), NoGoogle, TimeProvider.System);

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(
            () => broker.IssueForSourceAsync(App(PrivateKey.TrimEnd()[..^1]), BlueprintArtifactSourceType.Git, "https://github.com/acme/infra"));

        Assert.AreEqual(VerificationStatus.Misconfigured, refused.Status);
        Assert.Contains("cut short", refused.Message);
        Assert.IsEmpty(github.Requests);
    }

    // ── The directory (ADR010) ──

    /// <summary>
    /// A credential the installation declares for reading the directory, its secret held in the configuration as it is
    /// in a deployment.
    /// </summary>
    private static (Credential Credential, CredentialBroker Broker) DirectoryReader(
        CredentialIdentity identity, string secret, HttpMessageHandler provider, bool readsDirectory = true)
    {
        var credential = Credential.Declare("reader", QualifiedName.In("platform", "reader"), identity, Guid.CreateVersion7(), null, null);
        credential.Reconcile(credential.Name, identity, credential.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), readsDirectory, false, false, null);

        var config = new CredentialsConfig
        {
            Installation = { ["reader"] = new InstallationCredentialConfig { Type = identity.Type.ToString(), Secret = secret } }
        };

        return (credential, new CredentialBroker(
            new CredentialSecrets(Material, new InstallationCredentialSecrets(config)), new Clients(provider),
            new GoogleTokens(new Clients(provider), new OwnGoogleIdentity(), TimeProvider.System), TimeProvider.System));
    }

    // Why: the token reaches the Worker, so what it can do is the blast radius of a leaked one. Narrowed to reading
    // members of the one organisation, it can read nothing else the app can — not a repository, not a secret.
    [TestMethod]
    public async Task AnAppReadingTheDirectory_IsGivenATokenThatReadsMembers_OfTheOrganisationAsked()
    {
        // Given
        var github = new GitHub(request => request.RequestUri!.AbsolutePath switch
        {
            "/orgs/acme/installation" => Json(new { id = 9 }),
            "/app/installations/9/access_tokens" => Json(new { token = "ghs_members", expires_at = "2030-01-01T00:00:00Z" }),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
        var (app, broker) = DirectoryReader(new GitHubAppIdentity("42"), PrivateKey, github);

        // When
        var access = await broker.IssueForDirectoryAsync(app, "acme");

        // Then
        Assert.AreEqual("ghs_members", Assert.IsInstanceOfType<TokenAccess>(access).Token);
        Assert.AreEqual("Directory", access.Purpose);
        using var asked = JsonDocument.Parse(github.Requests[1].Body!);
        Assert.AreEqual("read", asked.RootElement.GetProperty("permissions").GetProperty("members").GetString());
        Assert.IsFalse(asked.RootElement.GetProperty("permissions").TryGetProperty("contents", out _));
    }

    // Why: the client secret stays here; the Worker is handed a Graph token, which expires within the hour.
    [TestMethod]
    public async Task AnEntraApp_IsExchangedForAGraphToken_ByItsClientCredentials()
    {
        // Given
        var entra = new GitHub(request => request.RequestUri!.AbsolutePath == "/contoso/oauth2/v2.0/token"
            ? Json(new { access_token = "graph-token", expires_in = 3599 })
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var (app, broker) = DirectoryReader(
            new EntraAppIdentity("contoso", "client"), "client-secret", entra);

        // When
        var access = await broker.IssueForDirectoryAsync(app, organization: null);

        // Then
        Assert.AreEqual("graph-token", Assert.IsInstanceOfType<TokenAccess>(access).Token);
        Assert.IsNotNull(access.ExpiresAt);
        var form = entra.Requests.Single().Body!;
        Assert.Contains("grant_type=client_credentials", form);
        Assert.Contains("client_id=client", form);
        Assert.Contains("scope=https%3A%2F%2Fgraph.microsoft.com%2F.default", form);
    }

    // Why: a service principal's own check is the Orchestrator's, for Azure Resource Manager — what a subscription is
    // reached through — at its emulator where it names one; no Worker is handed the secret to ask.
    [TestMethod]
    public async Task AServicePrincipal_IsAnsweredHere_ByATokenForResourceManager()
    {
        // Given
        var entra = new GitHub(request => request.RequestUri!.AbsolutePath == "/contoso/oauth2/v2.0/token"
            ? Json(new { access_token = "arm-token", expires_in = 3599 })
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var (principal, broker) = DirectoryReader(
            new AzureServicePrincipalIdentity("contoso", "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d", "https://floci-az.acme.test:4578"),
            "client-secret", entra, readsDirectory: false);

        // When
        var probe = await broker.IssueForIdentityCheckAsync(principal);

        // Then
        var answered = Assert.IsInstanceOfType<AnsweredIdentityProbe>(probe);
        Assert.AreEqual(nameof(VerificationStatus.Reachable), answered.Status);
        Assert.IsTrue(entra.Requests.All(each => each.Request.RequestUri!.Host == "floci-az.acme.test"));
        Assert.Contains("scope=https%3A%2F%2Fmanagement.azure.com%2F.default", entra.Requests[0].Body!);
        Assert.AreEqual("8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d", answered.AuthenticatedAs, "no token names the app");
    }

    // Why: a client id says nothing to a reader choosing a credential. Graph answers an app's name only to an app that
    // may read every app, so the name is read from a Graph token instead, where Entra writes it.
    [TestMethod]
    public async Task AServicePrincipal_IsKnownByTheNameEntraWritesInItsGraphToken()
    {
        // Given
        var entra = new GitHub(request => request.Content!.ReadAsStringAsync().Result.Contains("graph.microsoft.com", StringComparison.Ordinal)
            ? Json(new { access_token = NamedJwt("lembos-state-test"), expires_in = 3599 })
            : Json(new { access_token = "arm-token", expires_in = 3599 }));
        var (principal, broker) = DirectoryReader(
            new AzureServicePrincipalIdentity("contoso", "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d"),
            "client-secret", entra, readsDirectory: false);

        // When
        var answered = Assert.IsInstanceOfType<AnsweredIdentityProbe>(await broker.IssueForIdentityCheckAsync(principal));

        // Then
        Assert.AreEqual("lembos-state-test", answered.AuthenticatedAs);
        Assert.Contains("lembos-state-test (8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d)", answered.Message);
    }

    // Why: the name is only shown; a Graph token refused must not turn a principal Resource Manager accepts into a
    // failed check.
    [TestMethod]
    public async Task AServicePrincipalGraphRefuses_IsStillReachable_KnownByItsClientId()
    {
        // Given
        var entra = new GitHub(request => request.Content!.ReadAsStringAsync().Result.Contains("graph.microsoft.com", StringComparison.Ordinal)
            ? Json(new { error = "invalid_resource", error_description = "AADSTS500011: not found." }, HttpStatusCode.BadRequest)
            : Json(new { access_token = "arm-token", expires_in = 3599 }));
        var (principal, broker) = DirectoryReader(
            new AzureServicePrincipalIdentity("contoso", "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d"),
            "client-secret", entra, readsDirectory: false);

        // When
        var answered = Assert.IsInstanceOfType<AnsweredIdentityProbe>(await broker.IssueForIdentityCheckAsync(principal));

        // Then
        Assert.AreEqual(nameof(VerificationStatus.Reachable), answered.Status);
        Assert.AreEqual("8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d", answered.AuthenticatedAs);
    }

    private static string NamedJwt(string appName) =>
        $"e30.{Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { app_displayname = appName })).TrimEnd('=').Replace('+', '-').Replace('/', '_')}.c2ln";

    // ── Google ──

    private const string ServiceAccount = "deploy@acme-sandbox.iam.gserviceaccount.com";
    private const string FlociGcp = "https://floci-gcp.acme.test:4588";

    /// <summary>A service account's key file, as Google gives it, with a key made for the test.</summary>
    private static string KeyFile(string serviceAccount = ServiceAccount)
    {
        using var rsa = RSA.Create(2048);

        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account",
            ["project_id"] = "acme-sandbox",
            ["private_key_id"] = "0123456789abcdef",
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["client_email"] = serviceAccount,
            ["token_uri"] = "https://oauth2.googleapis.com/token"
        });
    }

    // Why: a key is the account's for as long as it lives, so it never leaves the Orchestrator: it is exchanged here for
    // a token, at the emulator where it names one, and only the token's issue says it works.
    [TestMethod]
    public async Task AServiceAccountKey_IsExchangedHere_ForAToken_AtItsEmulator()
    {
        // Given
        var key = KeyFile();
        var google = new GitHub(request => request.RequestUri!.AbsolutePath == "/oauth2/v4/token"
            ? Json(new { access_token = "gcp-token", expires_in = 3599, token_type = "Bearer" })
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var (credential, broker) = DirectoryReader(
            GcpServiceAccountKeyIdentity.For(GcpServiceAccountKey.Read(key), FlociGcp), key, google, readsDirectory: false);

        // When
        var answered = Assert.IsInstanceOfType<AnsweredIdentityProbe>(await broker.IssueForIdentityCheckAsync(credential));

        // Then
        Assert.AreEqual(nameof(VerificationStatus.Reachable), answered.Status);
        Assert.AreEqual(ServiceAccount, answered.AuthenticatedAs);
        var asked = google.Requests.Single();
        Assert.AreEqual("floci-gcp.acme.test", asked.Request.RequestUri!.Host);
        Assert.Contains("grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Ajwt-bearer", asked.Body!);
        Assert.DoesNotContain("PRIVATE KEY", asked.Body!, "the key signs the assertion; it is never sent");
    }

    // Why: a rotation that pasted another account's key would make every run act as that account. Found by the check,
    // before Google is asked, rather than by a run.
    [TestMethod]
    public async Task AKeyOfAnotherAccount_IsMisconfigured_BeforeGoogleIsAsked()
    {
        // Given
        var google = new GitHub(_ => throw new InvalidOperationException("Google is not asked."));
        var (credential, broker) = DirectoryReader(
            new GcpServiceAccountKeyIdentity(ServiceAccount, emulatorUrl: FlociGcp),
            KeyFile("intruder@acme-sandbox.iam.gserviceaccount.com"), google, readsDirectory: false);

        // When
        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(() => broker.IssueForIdentityCheckAsync(credential));

        // Then
        Assert.AreEqual(VerificationStatus.Misconfigured, refused.Status);
        Assert.Contains("intruder@acme-sandbox.iam.gserviceaccount.com", refused.Message);
        Assert.IsEmpty(google.Requests);
    }

    // Why: a key deleted in the console is refused by Google, and its words say so; the check reads as unauthorized, not
    // as a fault of the platform's.
    [TestMethod]
    public async Task AKeyGoogleRefuses_IsUnauthorized_InGooglesWords()
    {
        var key = KeyFile();
        var google = new GitHub(_ => Json(
            new { error = "invalid_grant", error_description = "Invalid JWT Signature." }, HttpStatusCode.BadRequest));
        var (credential, broker) = DirectoryReader(
            GcpServiceAccountKeyIdentity.For(GcpServiceAccountKey.Read(key), FlociGcp), key, google, readsDirectory: false);

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(() => broker.IssueForIdentityCheckAsync(credential));

        Assert.AreEqual(VerificationStatus.Unauthorized, refused.Status);
        Assert.Contains("Invalid JWT Signature", refused.Message);
    }

    // Why: impersonation is AWS's assumed role for Google: the Orchestrator's own identity asks IAM Credentials for the
    // account's token, so trust lives with the account's owner and no worker is handed a way to try.
    [TestMethod]
    public async Task AnImpersonation_IsAskedOfIamCredentials_AsTheOrchestratorsOwnIdentity()
    {
        // Given
        var google = new GitHub(_ => Json(new { accessToken = "impersonated", expireTime = "2030-01-01T00:00:00Z" }));
        var (credential, broker) = DirectoryReader(new GcpImpersonationIdentity(ServiceAccount), "", google, readsDirectory: false);

        // When
        var answered = Assert.IsInstanceOfType<AnsweredIdentityProbe>(await broker.IssueForIdentityCheckAsync(credential));

        // Then
        Assert.AreEqual(nameof(VerificationStatus.Reachable), answered.Status);
        var asked = google.Requests.Single();
        Assert.AreEqual(
            "https://iamcredentials.googleapis.com/v1/projects/-/serviceAccounts/deploy%40acme-sandbox.iam.gserviceaccount.com:generateAccessToken",
            asked.Request.RequestUri!.AbsoluteUri);
        Assert.AreEqual($"Bearer {OwnGoogleIdentity.Token}", asked.Request.Headers.Authorization!.ToString());
        Assert.Contains("https://www.googleapis.com/auth/cloud-platform", asked.Body!);
    }

    // Why: an emulator issues an emulated account's token to anybody who asks, and the Orchestrator has no Google identity
    // locally; asked without one, the emulator answers rather than the Orchestrator failing to find an identity.
    [TestMethod]
    public async Task AnImpersonationAtAnEmulator_IsAskedWithNoIdentity()
    {
        var google = new GitHub(_ => Json(new { accessToken = "impersonated", expireTime = "2030-01-01T00:00:00Z" }));
        var (credential, broker) = DirectoryReader(
            new GcpImpersonationIdentity(ServiceAccount, emulatorUrl: FlociGcp), "", google, readsDirectory: false);

        await broker.IssueForIdentityCheckAsync(credential);

        var asked = google.Requests.Single();
        Assert.AreEqual("floci-gcp.acme.test", asked.Request.RequestUri!.Host);
        Assert.IsNull(asked.Request.Headers.Authorization);
    }

    // Why: an account that does not trust the Orchestrator is refused with what to grant, and where: the role is on the
    // account, which its owner gives.
    [TestMethod]
    public async Task AnImpersonationGoogleForbids_SaysWhichRoleToGive()
    {
        var google = new GitHub(_ => Json(
            new { error = new { code = 403, message = "Permission 'iam.serviceAccounts.getAccessToken' denied." } },
            HttpStatusCode.Forbidden));
        var (credential, broker) = DirectoryReader(new GcpImpersonationIdentity(ServiceAccount), "", google, readsDirectory: false);

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(() => broker.IssueForIdentityCheckAsync(credential));

        Assert.AreEqual(VerificationStatus.Unauthorized, refused.Status);
        Assert.Contains("Service Account Token Creator", refused.Message);
        Assert.Contains("getAccessToken", refused.Message);
    }

    [TestMethod]
    public async Task AnEntraAppItRefuses_IsTheCheckAnswerUnauthorized()
    {
        var entra = new GitHub(_ => Json(new { error = "invalid_client", error_description = "AADSTS7000215: Invalid client secret provided." }, HttpStatusCode.Unauthorized));
        var (app, broker) = DirectoryReader(
            new EntraAppIdentity("contoso", "client"), "expired", entra);

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(() => broker.IssueForDirectoryAsync(app, null));

        Assert.AreEqual(VerificationStatus.Unauthorized, refused.Status);
        Assert.Contains("Invalid client secret", refused.Message);
    }

    [TestMethod]
    public async Task ADirectoryToken_IsHandedOverAsItIs()
    {
        var (token, broker) = DirectoryReader(new GitLabTokenIdentity("https://gitlab.example.test"), "glpat-directory", new GitHub(_ => throw new InvalidOperationException("Nothing is asked of a provider.")));

        var access = await broker.IssueForDirectoryAsync(token, null);

        Assert.AreEqual("glpat-directory", Assert.IsInstanceOfType<TokenAccess>(access).Token);
    }

    // Why: asked again where the secret is read — a caller that skipped the choice of credential must still not be
    // given one the directory is not read with.
    [TestMethod]
    public async Task ACredentialTheDirectoryIsNotReadWith_IsRefused()
    {
        var (token, broker) = DirectoryReader(
            new OktaTokenIdentity("https://acme.okta.com"), "glpat", new GitHub(_ => new HttpResponseMessage(HttpStatusCode.NotFound)),
            readsDirectory: false);

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(() => broker.IssueForDirectoryAsync(token, null));

        Assert.AreEqual(VerificationStatus.Misconfigured, refused.Status);
    }

    // ── The Teams bot (ADR019) ──

    private const string BotAppId = "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d";
    private const string Tenant = "72f988bf-86f1-41af-91ab-2d7cd011db47";

    /// <summary>A token as Entra issues one: unsigned here, since what it says is all the broker reads of it.</summary>
    private static string Jwt(params string[] roles) =>
        $"e30.{Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { roles })).TrimEnd('=').Replace('+', '-').Replace('/', '_')}.c2ln";

    private static (Credential Bot, CredentialBroker Broker) TeamsBot(HttpMessageHandler entra)
    {
        var identity = new TeamsBotIdentity(BotAppId, Tenant);
        var bot = Credential.Declare("teams", QualifiedName.In("platform", "teams"), identity, Guid.CreateVersion7(), null, null);
        bot.Reconcile(bot.Name, identity, bot.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), directory: false, notifications: true, false, null);

        var config = new CredentialsConfig
        {
            Installation = { ["teams"] = new InstallationCredentialConfig { Type = "TeamsBot", Notifications = true, Secret = "bot-secret" } }
        };

        return (bot, new CredentialBroker(new CredentialSecrets(Material, new InstallationCredentialSecrets(config)), new Clients(entra), NoGoogle, TimeProvider.System));
    }

    /// <summary>Entra, issuing the Connector's token and Graph's — Graph's with <paramref name="graphRoles"/>.</summary>
    private static GitHub Entra(params string[] graphRoles) => new(request =>
        request.Content!.ReadAsStringAsync().Result.Contains("graph.microsoft.com", StringComparison.Ordinal)
            ? Json(new { access_token = Jwt(graphRoles), expires_in = 3599 })
            : Json(new { access_token = "connector-token", expires_in = 3599 }));

    // Why: a secret Entra accepts says nothing of what the app may read; a bot that cannot look people up would pass its
    // check and then refuse every person who connects their Teams.
    [TestMethod]
    public async Task ATeamsBot_IsAskedForBothItsTokensHere_AndReachableOnlyWhenGraphLetsItLookPeopleAndTeamsUp()
    {
        // Given
        var entra = Entra("User.Read.All", "Channel.ReadBasic.All");
        var (bot, broker) = TeamsBot(entra);

        // When
        var probe = await broker.IssueForIdentityCheckAsync(bot);

        // Then
        var answered = Assert.IsInstanceOfType<AnsweredIdentityProbe>(probe, "the secret never leaves to be presented");
        Assert.AreEqual("Reachable", answered.Status);
        Assert.AreEqual(BotAppId, answered.AuthenticatedAs);
        Assert.HasCount(2, entra.Requests);
        Assert.IsTrue(entra.Requests.All(each => each.Request.RequestUri!.AbsolutePath == $"/{Tenant}/oauth2/v2.0/token"));
        Assert.Contains("scope=https%3A%2F%2Fapi.botframework.com%2F.default", entra.Requests[0].Body!);
    }

    [TestMethod]
    [DataRow(new[] { "Channel.ReadBasic.All" }, "User.Read.All")]
    [DataRow(new[] { "Directory.Read.All" }, "Channel.ReadBasic.All")]
    [DataRow(new string[0], "User.Read.All and Channel.ReadBasic.All")]
    public async Task ATeamsBotGraphDoesNotLetLookUp_IsMisconfigured_NamingWhatToGrant(string[] roles, string expected)
    {
        var (bot, broker) = TeamsBot(Entra(roles));

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(() => broker.IssueForIdentityCheckAsync(bot));

        Assert.AreEqual(VerificationStatus.Misconfigured, refused.Status);
        Assert.Contains(expected, refused.Message);
    }

    [TestMethod]
    public async Task ATeamsBotEntraRefuses_IsUnauthorized_WithEntrasReason()
    {
        var (bot, broker) = TeamsBot(new GitHub(_ => Json(
            new { error = "invalid_client", error_description = "AADSTS7000222: The provided client secret keys are expired." },
            HttpStatusCode.Unauthorized)));

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(() => broker.IssueForIdentityCheckAsync(bot));

        Assert.AreEqual(VerificationStatus.Unauthorized, refused.Status);
        Assert.Contains("client secret keys are expired", refused.Message);
        Assert.Contains(BotAppId, refused.Message);
    }

    // Why: only the bot the installation marks as posting is given a token to post with — a Teams bot that is not, or
    // anything else, is refused before its secret is read.
    [TestMethod]
    public async Task ACredentialThatDoesNotPost_IsGivenNoTokenToPostWith()
    {
        var entra = Entra();
        var identity = new TeamsBotIdentity(BotAppId, Tenant);
        var idle = Credential.Declare("teams", QualifiedName.In("platform", "teams"), identity, Guid.CreateVersion7(), null, null);
        var (_, broker) = TeamsBot(entra);

        var refused = await Assert.ThrowsExactlyAsync<CredentialRefusedException>(() => broker.IssueForNotificationsAsync(idle));

        Assert.AreEqual(VerificationStatus.Misconfigured, refused.Status);
        Assert.IsEmpty(entra.Requests);
    }

    private static void AssertSignedBy(string jwt, string issuer)
    {
        var parts = jwt.Split('.');
        Assert.HasCount(3, parts);

        var payload = JsonDocument.Parse(Base64UrlDecode(parts[1])).RootElement;
        Assert.AreEqual(issuer, payload.GetProperty("iss").GetString());

        using var rsa = RSA.Create();
        rsa.ImportFromPem(PrivateKey);
        Assert.IsTrue(rsa.VerifyData(
            Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64UrlDecode(parts[2]),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '='));
    }
}
