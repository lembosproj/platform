using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// A credential is who the platform says it is, wherever it is presented — so the rules here are about the identity
/// each type needs, and about what a rotation may not drop.
/// </summary>
[TestClass]
public class CredentialTests
{
    private const string GitHubHostKey = "SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU";

    private static ProtectedSecret Secret() => new("ciphertext", "test-purpose", DateTimeOffset.UtcNow);

    private static Credential Of(CredentialIdentity identity) =>
        Credential.Register(QualifiedName.In("platform", "credential"), identity, Secret(), Guid.CreateVersion7(), null, null);

    private static SigningKeyCredential SigningKey() =>
        SigningKeyCredential.Generate(QualifiedName.In("webhooks", "signing-key"), Secret(), Guid.CreateVersion7(), null, null);

    [TestMethod]
    public void AGitHubAppWithoutAnAppId_IsRefused()
    {
        var register = () => Of(new GitHubAppIdentity(appId: null));

        Assert.Contains("app's id", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    [TestMethod]
    public void AnSshKey_DefaultsItsUserToGit()
    {
        Assert.AreEqual("git", new SshKeyIdentity(user: null, "github.com", GitHubHostKey).User);
    }

    // Why: the fingerprint is the only thing that authenticates the server. A key presented to whatever answers
    // for the host fetches whatever that answers with, and the execution agent applies it — so an SSH credential
    // that pins nothing is refused at registration rather than trusted at every fetch.
    [TestMethod]
    public void AnSshKeyWithoutAHostKeyFingerprint_IsRefused()
    {
        var register = () => Of(new SshKeyIdentity(user: null, "github.com", hostKeyFingerprint: null));

        Assert.Contains("host key fingerprint", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    [TestMethod]
    public void AnSshKeyWithAFingerprintThatIsNotSha256_IsRefused()
    {
        var register = () => Of(new SshKeyIdentity(user: null, "github.com", "MD5:16:27:ac:a5"));

        Assert.Contains("SHA256", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    // Why: rotating replaces the identity with the secret, and a rotation that dropped the fingerprint would
    // unpin the host under a credential that read as pinned a moment ago.
    [TestMethod]
    public void Rotate_WithoutAHostKeyFingerprint_IsRefused()
    {
        var credential = Of(new SshKeyIdentity(user: null, "github.com", GitHubHostKey));

        var rotate = () => credential.Rotate(new SshKeyIdentity(user: null, "github.com", hostKeyFingerprint: null), Secret(), Guid.CreateVersion7());

        Assert.Contains("host key fingerprint", Assert.ThrowsExactly<OrchestratorDomainException>(rotate).Message);
    }

    // Why: the rotation is what the rules presenting it are re-checked on, so it has to be announced.
    [TestMethod]
    public void Rotate_ReplacesTheSecret_AndSaysSo()
    {
        // Given
        var credential = Of(new HttpsTokenIdentity("x-access-token", "https://github.com"));
        credential.ClearDomainEvents();
        var rotated = new ProtectedSecret("new", "test-purpose", DateTimeOffset.UtcNow.AddMinutes(1));

        // When
        credential.Rotate(new HttpsTokenIdentity("bot", "https://github.com"), rotated, null);

        // Then
        Assert.AreSame(rotated, Assert.IsInstanceOfType<PortalOrigin>(credential.Origin).Secret);
        Assert.AreEqual(new HttpsTokenIdentity("bot", "https://github.com"), credential.Identity);
        Assert.HasCount(1, credential.DomainEvents!.OfType<CredentialRotatedDomainEvent>());
    }

    // Why: a registry takes a username and a token; an app key or a deploy key would cover nothing there.
    [TestMethod]
    [DataRow(CredentialType.HttpsToken, true)]
    [DataRow(CredentialType.GitHubApp, false)]
    [DataRow(CredentialType.SshKey, false)]
    public void OnlyAToken_OpensAnOciRegistry(CredentialType type, bool opens)
    {
        var credential = Of(CredentialIdentity.For(
            type, username: "bot", appId: "1", hostKeyFingerprint: GitHubHostKey, url: "https://github.com",
            host: "github.com"));

        Assert.AreEqual(opens, credential.CanFetch(BlueprintArtifactSourceType.Oci));
        Assert.IsTrue(credential.CanFetch(BlueprintArtifactSourceType.Git));
    }

    // ── Declared by the installation ──

    private static Credential Declared(string key = "github") =>
        Credential.Declare(key, QualifiedName.In(Credential.DefaultDeclaredNamespace, key),
            new HttpsTokenIdentity("x-access-token", "https://github.com"), Guid.CreateVersion7(), null, null);

    // Why: the next start reconciles by id, so a declared credential has to be found again — with its audit trail and
    // its checks — rather than declared anew every time the Orchestrator restarts.
    [TestMethod]
    public void ADeclaredCredential_HasTheSameIdForTheSameKey_InThePlatformNamespaceByDefault()
    {
        var credential = Declared();

        Assert.AreEqual(Credential.DeclaredId("github"), credential.Id);
        Assert.AreEqual(Credential.DeclaredId("GitHub"), credential.Id);
        Assert.AreNotEqual(Credential.DeclaredId("gitlab"), credential.Id);
        Assert.AreEqual("platform/github", credential.Name.ToString());
        Assert.IsInstanceOfType<InstallationOrigin>(credential.Origin);
    }

    // Why: the configuration is the credential, so an edit made in the Portal would be undone by the next start — and
    // until then the two would disagree about where its secret goes.
    [TestMethod]
    public void ADeclaredCredential_RefusesEveryEditFromThePortal()
    {
        var credential = Declared();
        Action[] edits =
        [
            () => credential.Rename(QualifiedName.In("platform", "renamed"), null),
            () => credential.UpdateDescription("changed", null),
            () => credential.Rotate(new HttpsTokenIdentity("bot", "https://github.com"), Secret(), null),
            () => credential.ReplaceSourceAccess(BlueprintArtifactSourceType.Git, ["https://github.com/acme"], null),
            () => credential.Remove(null),
            credential.EnsureManagedHere
        ];

        foreach (var edit in edits)
            Assert.Contains("declared by the installation", Assert.ThrowsExactly<OrchestratorDomainException>(edit).Message);
    }

    // Why: a credential is one type for its life. A declaration of another type is a credential of its own, which the
    // reconcile puts in this one's place; changed in place, it would keep what it opened for the old transport.
    [TestMethod]
    public void Reconcile_WithAnotherType_IsRefused()
    {
        // Given
        var credential = Declared();

        // When / Then
        Assert.Contains("replaces it", Assert.ThrowsExactly<OrchestratorDomainException>(() => credential.Reconcile(
            credential.Name, new SshKeyIdentity(user: null, "github.com", GitHubHostKey), credential.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), false, false, false, null)).Message);
        Assert.AreEqual(CredentialType.HttpsToken, credential.Type);
    }

    // Why: the secret is in the configuration and never here, so a rotation there cannot be compared — presenting it
    // again on every start is the only way the platform finds out.
    [TestMethod]
    public void Reconcile_AsksForACheck_EvenWhenNothingChanged()
    {
        // Given
        var credential = Declared();
        var opens = new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>> { [BlueprintArtifactSourceType.Git] = ["https://github.com/acme"] };
        credential.Reconcile(credential.Name, new HttpsTokenIdentity("x-access-token", "https://github.com"), credential.OwnerId, null, opens, false, false, false, null);
        credential.RecordSourceAccessVerification(BlueprintArtifactSourceType.Git, VerificationStatus.Reachable, "accepted", DateTimeOffset.UtcNow);
        credential.ClearDomainEvents();

        // When
        credential.Reconcile(credential.Name, new HttpsTokenIdentity("x-access-token", "https://github.com"), credential.OwnerId, null, opens, false, false, false, null);

        // Then
        Assert.HasCount(1, credential.DomainEvents!.OfType<CredentialCheckRequestedDomainEvent>());
        Assert.IsEmpty(credential.DomainEvents!.OfType<CredentialSourceAccessChangedDomainEvent>());
        Assert.IsEmpty(credential.DomainEvents!.OfType<CredentialDeclarationChangedDomainEvent>());
        Assert.IsTrue(credential.SourceAccess.Single().IsCheckPending);
    }

    // Why: the id is the configuration key's, so moving a declaration to another namespace is the same credential
    // renamed — its trail and its checks kept — not a second one beside it.
    [TestMethod]
    public void Reconcile_InAnotherNamespace_RenamesTheSameCredential()
    {
        var credential = Declared();
        var id = credential.Id;

        credential.Reconcile(QualifiedName.In("source", "github"),
            new HttpsTokenIdentity("x-access-token", "https://github.com"), credential.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), false, false, false, null);

        Assert.AreEqual(id, credential.Id);
        Assert.AreEqual("source/github", credential.Name.ToString());
        Assert.HasCount(1, credential.DomainEvents!.OfType<CredentialRenamedDomainEvent>());
    }

    // Why: the installation's declaration wins a clash with a credential registered before it, and whoever registered
    // that credential has to be able to see where its prefix went — and that the rest of what it opens is untouched.
    [TestMethod]
    public void APortalCredential_YieldsADeclaredPrefix_KeepingTheRest_AndSaysToWhom()
    {
        // Given
        var portal = Credential.Register(QualifiedName.In("team", "token"),
            new HttpsTokenIdentity("x-access-token", "https://github.com"), Secret(), Guid.CreateVersion7(), null, null);
        portal.ReplaceSourceAccess(BlueprintArtifactSourceType.Git, ["https://github.com/acme", "https://github.com/other"], null);
        portal.ClearDomainEvents();

        // When
        portal.YieldTo(Declared(), BlueprintArtifactSourceType.Git, ["https://github.com/acme"], null);

        // Then
        Assert.AreSequenceEqual(["https://github.com/other"], [.. portal.SourceAccess.Single().UrlPrefixes]);
        var yielded = portal.DomainEvents!.OfType<CredentialPrefixesYieldedDomainEvent>().Single();
        Assert.AreEqual("platform/github", yielded.DeclaredCredentialName);
        Assert.AreSequenceEqual(["https://github.com/acme"], [.. yielded.UrlPrefixes]);
    }

    // ── The directory (ADR010) ──

    private static readonly IReadOnlyDictionary<BlueprintArtifactSourceType, IReadOnlyList<string>> OpensNothing =
        new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>();

    private static Credential DeclaredDirectoryToken()
    {
        var credential = Credential.Declare(
            "okta", QualifiedName.In("platform", "okta"), new OktaTokenIdentity("https://acme.okta.com"),
            Guid.CreateVersion7(), null, null);
        credential.Reconcile(credential.Name, new OktaTokenIdentity("https://acme.okta.com"), credential.OwnerId, null,
            OpensNothing, directory: true, false, false, null);
        credential.ClearDomainEvents();
        return credential;
    }

    // Why: the installation names the one credential its directory is read with; marking it is what the broker and
    // the sync ask, and a read nobody has made yet must say so rather than look healthy.
    [TestMethod]
    public void Reconcile_ForTheDirectory_AllowsIt_AndAsksForItToBeRead()
    {
        // When
        var credential = DeclaredDirectoryToken();

        // Then
        Assert.IsTrue(credential.Allows(CredentialPurpose.Directory));
        Assert.IsFalse(credential.Allows(CredentialPurpose.SourceAccess));
        Assert.AreEqual(VerificationStatus.Unknown, credential.Directory!.VerificationStatus);
        Assert.IsTrue(credential.Directory.IsCheckPending);
    }

    [TestMethod]
    public void Reconcile_NoLongerForTheDirectory_StopsTheUse()
    {
        // Given
        var credential = DeclaredDirectoryToken();

        // When
        credential.Reconcile(credential.Name, new OktaTokenIdentity("https://acme.okta.com"), credential.OwnerId, null,
            OpensNothing, directory: false, false, false, null);

        // Then
        Assert.IsNull(credential.Directory);
        Assert.IsFalse(credential.DomainEvents!.OfType<CredentialDirectoryUseChangedDomainEvent>().Single().Used);
    }

    // Why: an SSH key cannot read a directory; accepting the configuration would leave a sync that fails every quarter
    // of an hour for a reason a start could have named.
    [TestMethod]
    public void Reconcile_ForTheDirectory_WithATypeThatCannotRead_IsRefused()
    {
        var credential = Declared();

        Assert.ThrowsExactly<OrchestratorDomainException>(() => credential.Reconcile(
            credential.Name, new SshKeyIdentity(user: null, "github.com", GitHubHostKey), credential.OwnerId,
            null, OpensNothing, directory: true, false, false, null));
    }

    // Why: "when was the roster last read whole" is what an administrator needs when nobody new can sign in, and a
    // failed read must not erase it.
    [TestMethod]
    public void RecordDirectoryVerification_KeepsTheLastWholeRead_ThroughAFailure()
    {
        // Given
        var credential = DeclaredDirectoryToken();
        var read = new DateTimeOffset(2026, 10, 31, 9, 0, 0, TimeSpan.Zero);
        credential.RecordDirectoryVerification(VerificationStatus.Reachable, null, 120, read);
        credential.ClearDomainEvents();

        // When
        credential.RecordDirectoryVerification(VerificationStatus.Unauthorized, "401 from Okta", null, read.AddMinutes(15));

        // Then
        Assert.AreEqual(VerificationStatus.Unauthorized, credential.Directory!.VerificationStatus);
        Assert.AreEqual(read, credential.Directory.LastReadAt);
        Assert.AreEqual(120, credential.Directory.RosterSize);
        Assert.IsFalse(credential.Directory.IsCheckPending);
        Assert.AreEqual("Directory", credential.DomainEvents!.OfType<CredentialVerificationChangedDomainEvent>().Single().Purpose);
    }

    [TestMethod]
    public void RecordDirectoryVerification_TheSameAnswerAgain_RaisesNothing()
    {
        // Given
        var credential = DeclaredDirectoryToken();
        credential.RecordDirectoryVerification(VerificationStatus.Reachable, null, 120, DateTimeOffset.UtcNow);
        credential.ClearDomainEvents();

        // When
        credential.RecordDirectoryVerification(VerificationStatus.Reachable, null, 121, DateTimeOffset.UtcNow);

        // Then
        Assert.IsEmpty(credential.DomainEvents ?? []);
        Assert.AreEqual(121, credential.Directory!.RosterSize);
    }

    [TestMethod]
    public void AnEntraApp_NeedsItsTenantAndClientId()
    {
        Assert.ThrowsExactly<OrchestratorDomainException>(() => Credential.Declare(
            "entra", QualifiedName.In("platform", "entra"), new EntraAppIdentity(tenantId: null, clientId: "client"),
            Guid.CreateVersion7(), null, null));

        var credential = Credential.Declare(
            "entra", QualifiedName.In("platform", "entra"),
            new EntraAppIdentity(tenantId: "contoso", clientId: "client"), Guid.CreateVersion7(), null, null);

        Assert.AreEqual("contoso", ((EntraAppIdentity)credential.Identity).TenantId);
        Assert.IsTrue(credential.CanReadDirectory);
        Assert.IsFalse(credential.CanFetch(BlueprintArtifactSourceType.Git));
    }

    // Why: a directory's token has no username, so presented to a git host it would be refused — it opens no source.
    [TestMethod]
    public void ADirectoryToken_OpensNoSource() =>
        Assert.IsFalse(DeclaredDirectoryToken().CanFetch(BlueprintArtifactSourceType.Oci));

    // ── For execution targets ──

    private static Credential Holding(CredentialIdentity identity, ProtectedSecret? secret) =>
        Credential.Register(QualifiedName.In("platform", "target-credential"), identity, secret, Guid.CreateVersion7(), null, null);

    [TestMethod]
    public void ARole_HoldsNoSecretAndIsAssumed()
    {
        var role = Holding(new AwsRoleIdentity("arn:aws:iam::123456789012:role/deployer", "lembos"), secret: null);

        Assert.IsNull(Assert.IsInstanceOfType<PortalOrigin>(role.Origin).Secret);
        Assert.AreEqual(CredentialMethod.AwsAssumeRole, role.TargetMethod);
        Assert.AreEqual(CredentialProvider.Aws, role.Provider);
        CollectionAssert.AreEqual(new[] { CredentialPurpose.ExecutionTarget }, role.Purposes.ToArray());
    }

    // Why: a secret given to a type that proves nothing with one would be stored forever and never used.
    [TestMethod]
    public void ARoleGivenASecret_IsRefused()
    {
        var register = () => Holding(new AwsRoleIdentity("arn:aws:iam::123456789012:role/deployer"), Secret());

        Assert.Contains("holds no secret", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    [TestMethod]
    public void ARoleArnThatIsNotOne_IsRefused()
    {
        var register = () => Holding(new AwsRoleIdentity("deployer"), secret: null);

        Assert.Contains("not a role ARN", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    [TestMethod]
    public void AnAccessKeyWithoutItsSecret_IsRefused()
    {
        var register = () => Holding(new AwsAccessKeyIdentity("AKIAEXAMPLE"), secret: null);

        Assert.Contains("needs its secret", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    [TestMethod]
    public void AClientCertificateThatIsNotPem_IsRefused()
    {
        var register = () => Holding(new KubeClientCertificateIdentity("MIIB", "https://k8s.example.test:6443"), Secret());

        Assert.Contains("not PEM", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    // Why: a type decides the transport and every rule after it, so a rotation that changed it would be a different
    // credential under the old one's name, trail and targets.
    [TestMethod]
    public void RotatingWithAnotherTypesIdentity_IsRefused()
    {
        var kubeconfig = Holding(new KubeConfigIdentity(), Secret());

        var rotate = () => kubeconfig.Rotate(new AwsRoleIdentity("arn:aws:iam::1:role/x"), secret: null, null);

        Assert.Contains("stays one", Assert.ThrowsExactly<OrchestratorDomainException>(rotate).Message);
        Assert.AreEqual(CredentialProvider.Kubernetes, kubeconfig.Provider);
    }

    // Why: the flat fields the API and the configuration give are read by the type they name, and only by it — a
    // stray field from another type's form is not kept.
    [TestMethod]
    public void AnIdentityGivenFlat_KeepsOnlyItsOwnTypesFields()
    {
        var identity = CredentialIdentity.For(
            CredentialType.AwsRole, username: "ignored", roleArn: "arn:aws:iam::1:role/x", externalId: "lembos");

        Assert.AreEqual(new AwsRoleIdentity("arn:aws:iam::1:role/x", "lembos"), identity);
    }

    // ── Cloudflare's tokens ──

    // Why: who owns a token decides where it is verified, and neither of Cloudflare's endpoints answers for the other's
    // tokens — so the account is said, and a token said to be a user's is asked at the user's.
    [TestMethod]
    public void ACloudflareToken_IsVerifiedWhereItsOwnerIs()
    {
        // Given / When
        var account = Holding(new CloudflareApiTokenIdentity("023E105F4ECEF8AD9CA31A8372D0C353"), Secret());
        var user = Holding(new CloudflareApiTokenIdentity(), Secret());

        // Then
        Assert.AreEqual(
            "https://api.cloudflare.com/client/v4/accounts/023e105f4ecef8ad9ca31a8372d0c353", account.Identity.Issuer);
        Assert.AreEqual("https://api.cloudflare.com/client/v4/user", user.Identity.Issuer);
        Assert.AreEqual(CredentialMethod.CloudflareApiToken, user.TargetMethod);
        Assert.AreEqual(CredentialProvider.Cloudflare, user.Provider);
        CollectionAssert.AreEqual(new[] { CredentialPurpose.ExecutionTarget }, user.Purposes.ToArray());
    }

    // Why: a token that stops working on a known day should say so before it does, and an answer that is not an
    // acceptance says nothing of when the token ends — nor does a check since forgotten by a rotation.
    [TestMethod]
    public void WhenItsIssuerSaysItExpires_IsKeptWithAnAcceptance_AndForgottenOtherwise()
    {
        // Given
        var token = Holding(new CloudflareApiTokenIdentity(), Secret());
        var expires = DateTimeOffset.UtcNow.AddHours(3);

        // When
        token.RecordIdentityVerification(VerificationStatus.Reachable, "accepted", "dns", DateTimeOffset.UtcNow, expiresAt: expires);
        var accepted = token.IdentityCheck.ExpiresAt;
        token.RecordIdentityVerification(VerificationStatus.Unauthorized, "refused", null, DateTimeOffset.UtcNow, expiresAt: expires);
        var refused = token.IdentityCheck.ExpiresAt;
        token.RecordIdentityVerification(VerificationStatus.Reachable, "accepted", "dns", DateTimeOffset.UtcNow, expiresAt: expires);
        token.Rotate(new CloudflareApiTokenIdentity(), Secret(), null);

        // Then
        Assert.AreEqual(expires, accepted);
        Assert.IsNull(refused);
        Assert.IsNull(token.IdentityCheck.ExpiresAt);
    }

    [TestMethod]
    public void ACloudflareAccountIdThatIsNotOne_IsRefused_SayingHowOneIsWritten()
    {
        // When
        var build = () => new CloudflareApiTokenIdentity("acme");

        // Then
        Assert.Contains("32 hexadecimal characters", Assert.ThrowsExactly<OrchestratorDomainException>(build).Message);
    }

    [TestMethod]
    public void ACloudflareTokenWithoutItsSecret_IsRefused()
    {
        // When
        var register = () => Holding(new CloudflareApiTokenIdentity(), secret: null);

        // Then
        Assert.Contains("needs its secret", Assert.ThrowsExactly<OrchestratorDomainException>(register).Message);
    }

    // ── Azure's ──

    // Why: a service principal's secret is presented to Entra by the Orchestrator alone, so its own check is asked where
    // it is held; a managed identity is the Worker's, and only the Worker can ask for its token.
    [TestMethod]
    public void AServicePrincipal_IsCheckedWhereHeld_AndAManagedIdentity_WhereItRuns()
    {
        // Given / When
        var principal = Holding(new AzureServicePrincipalIdentity("contoso", "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d"), Secret());
        var ambient = Holding(new AzureAmbientIdentity(), secret: null);

        // Then
        Assert.AreEqual(CredentialMethod.AzureServicePrincipal, principal.TargetMethod);
        Assert.IsTrue(principal.Identity.IsCheckedByTheOrchestrator);
        Assert.AreEqual("https://login.microsoftonline.com/contoso", principal.Identity.Issuer);
        Assert.AreEqual(CredentialMethod.AzureAmbient, ambient.TargetMethod);
        Assert.IsFalse(ambient.Identity.IsCheckedByTheOrchestrator);
        Assert.IsNull(Assert.IsInstanceOfType<PortalOrigin>(ambient.Origin).Secret);
    }

    // Why: an emulator answers for Entra and Azure at one address, so a service principal checked against it asks there.
    [TestMethod]
    public void AnEmulatedServicePrincipal_IsAskedAtItsEmulator()
    {
        var principal = new AzureServicePrincipalIdentity(
            "00000000-0000-0000-0000-000000000002", "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d", "https://floci-az.acme.test:4578");

        Assert.AreEqual("https://floci-az.acme.test:4578/00000000-0000-0000-0000-000000000002", principal.Authority);
    }

    [TestMethod]
    [DataRow("my-app")]
    [DataRow("42")]
    public void AClientIdThatIsNotAGuid_IsRefused_SayingWhereItIsShown(string clientId)
    {
        var principal = () => new AzureServicePrincipalIdentity("contoso", clientId);
        var ambient = () => new AzureAmbientIdentity(clientId);

        Assert.Contains("Overview page", Assert.ThrowsExactly<OrchestratorDomainException>(principal).Message);
        Assert.Contains("Overview page", Assert.ThrowsExactly<OrchestratorDomainException>(ambient).Message);
    }

    // ── Google's ──

    private const string ServiceAccount = "deploy@acme-sandbox.iam.gserviceaccount.com";

    private static string KeyFile(string? type = "service_account", string? clientEmail = ServiceAccount, string? universe = null) =>
        System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string?>
        {
            ["type"] = type,
            ["client_email"] = clientEmail,
            ["private_key"] = "-----BEGIN PRIVATE KEY-----\nMIIB\n-----END PRIVATE KEY-----\n",
            ["private_key_id"] = "0123456789abcdef",
            ["universe_domain"] = universe
        }.Where(field => field.Value is not null).ToDictionary());

    // Why: a key is the account's for as long as it lives, so it is checked and exchanged where it is held; an
    // impersonation is asked as the Orchestrator's own identity; the worker's identity is the worker's to ask.
    [TestMethod]
    public void AKeyAndAnImpersonation_AreCheckedByTheOrchestrator_AndTheWorkersIdentity_WhereItRuns()
    {
        // Given / When
        var key = Holding(new GcpServiceAccountKeyIdentity(ServiceAccount), Secret());
        var impersonation = Holding(new GcpImpersonationIdentity(ServiceAccount), secret: null);
        var ambient = Holding(new GcpAmbientIdentity(), secret: null);

        // Then
        Assert.AreEqual(CredentialMethod.GcpServiceAccountKey, key.TargetMethod);
        Assert.IsTrue(key.Identity.IsCheckedByTheOrchestrator);
        Assert.AreEqual("https://oauth2.googleapis.com/token", key.Identity.Issuer);
        Assert.AreEqual(CredentialMethod.GcpImpersonation, impersonation.TargetMethod);
        Assert.IsTrue(impersonation.Identity.IsCheckedByTheOrchestrator);
        Assert.IsFalse(impersonation.Identity.HoldsSecret);
        Assert.AreEqual(CredentialMethod.GcpAmbient, ambient.TargetMethod);
        Assert.IsFalse(ambient.Identity.IsCheckedByTheOrchestrator);
        Assert.AreEqual(CredentialProvider.Google, ambient.Identity.Provider);
    }

    // Why: an emulator answers for Google at one address, so a key is exchanged and an account impersonated there.
    [TestMethod]
    public void AnEmulatedKeyAndImpersonation_AreAskedAtTheEmulator()
    {
        var key = new GcpServiceAccountKeyIdentity(ServiceAccount, emulatorUrl: "https://floci-gcp.acme.test:4588");
        var impersonation = new GcpImpersonationIdentity(ServiceAccount, emulatorUrl: "https://floci-gcp.acme.test:4588/");

        Assert.AreEqual("https://floci-gcp.acme.test:4588/oauth2/v4/token", key.TokenUrl);
        Assert.AreEqual("https://floci-gcp.acme.test:4588", impersonation.CredentialsUrl);
    }

    // Why: a credential from one universe is not accepted in another, so a sovereign cloud's key is in its own universe
    // and its cloud is that universe — what a target's same-cloud rule compares.
    [TestMethod]
    public void AKeyFile_NamesTheAccountItIsFor_InItsUniverse()
    {
        var google = GcpServiceAccountKeyIdentity.For(GcpServiceAccountKey.Read(KeyFile()));
        var sovereign = GcpServiceAccountKeyIdentity.For(GcpServiceAccountKey.Read(KeyFile(universe: "apis-tpczero.goog")));

        Assert.AreEqual(ServiceAccount, google.ServiceAccount);
        Assert.AreEqual("googleapis.com", google.CloudName);
        Assert.AreEqual("apis-tpczero.goog", sovereign.CloudName);
        Assert.AreEqual("https://oauth2.apis-tpczero.goog/token", sovereign.TokenUrl);
    }

    // Why: a file that is not a service account's key would fail later at Google with an error about a signature; refused
    // where it is given, the refusal says what the file is instead.
    [TestMethod]
    public void AFileThatIsNotAServiceAccountsKey_IsRefused_SayingWhatItIs()
    {
        Assert.Contains("not JSON", Assert.ThrowsExactly<OrchestratorDomainException>(() => GcpServiceAccountKey.Read("not json")).Message);
        Assert.Contains("'authorized_user'", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => GcpServiceAccountKey.Read(KeyFile(type: "authorized_user"))).Message);
        Assert.Contains("client_email", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => GcpServiceAccountKey.Read(KeyFile(clientEmail: null))).Message);
    }

    [TestMethod]
    [DataRow("deploy")]
    [DataRow("deploy@acme")]
    [DataRow("a@b@c.com")]
    public void AServiceAccountThatIsNotAnEmail_IsRefused_WithAnExample(string serviceAccount)
    {
        Assert.Contains("iam.gserviceaccount.com",
            Assert.ThrowsExactly<OrchestratorDomainException>(() => new GcpImpersonationIdentity(serviceAccount)).Message);
    }

    // ── Which of AWS's clouds (ADR011) ──

    // Why: a GovCloud role assumed through the commercial STS is refused there, so its partition is the one its ARN
    // names — and its own check asks inside it.
    [TestMethod]
    public void ARole_IsInThePartitionItsArnNames()
    {
        var role = new AwsRoleIdentity("arn:aws-us-gov:iam::123456789012:role/deployer");

        Assert.AreEqual(AwsPartition.AwsUsGov, role.Partition);
        Assert.AreEqual("aws-us-gov", role.CloudName);
        Assert.AreEqual("https://sts.us-gov-west-1.amazonaws.com", role.Issuer);
    }

    [TestMethod]
    public void ARoleGivenAPartitionItsArnDoesNotName_IsRefused()
    {
        var identity = () => CredentialIdentity.For(
            CredentialType.AwsRole, roleArn: "arn:aws:iam::123456789012:role/deployer", cloud: "aws-cn");

        Assert.Contains("ARN's partition", Assert.ThrowsExactly<OrchestratorDomainException>(identity).Message);
    }

    [TestMethod]
    public void APartitionAwsDoesNotHave_IsRefused_NamingTheOnesItHas()
    {
        var identity = () => CredentialIdentity.For(CredentialType.AwsAccessKey, username: "AKIAEXAMPLE", cloud: "aws-mars");

        Assert.Contains("aws, aws-us-gov, aws-cn", Assert.ThrowsExactly<OrchestratorDomainException>(identity).Message);
    }

    // Why: an emulator is not a partition. It is where the check asks, whatever partition the key says it is from.
    [TestMethod]
    public void AnEmulatedKey_IsAskedAtItsEmulator()
    {
        var key = new AwsAccessKeyIdentity("floci", AwsPartition.AwsUsGov, "https://floci.example.test:4566");

        Assert.AreEqual("https://floci.example.test:4566", key.Issuer);
        Assert.AreEqual("aws-us-gov", key.CloudName);
    }

    // Why: the targets naming it were checked against the partition it was issued in. A rotation that moved it would
    // leave every one of them naming a key its account refuses.
    [TestMethod]
    public void RotatingIntoAnotherPartition_IsRefused()
    {
        var key = Holding(new AwsAccessKeyIdentity("AKIAEXAMPLE"), Secret());

        var rotate = () => key.Rotate(new AwsAccessKeyIdentity("AKIAGOVKEY", AwsPartition.AwsUsGov), Secret(), null);

        Assert.Contains("stays there", Assert.ThrowsExactly<OrchestratorDomainException>(rotate).Message);
        Assert.AreEqual("aws", key.Identity.CloudName);
    }

    // ── Its own check (ADR018) ──

    // Why: a credential nothing uses yet is still one somebody registered to use; asked of its issuer at once, a wrong
    // token reads as wrong before the first target or source trips over it.
    [TestMethod]
    public void ANewCredential_AsksItsIssuer_BeforeAnythingUsesIt()
    {
        var token = Holding(new KubeTokenIdentity("https://k8s.example.test:6443"), Secret());

        Assert.IsTrue(token.IdentityCheck.IsCheckPending);
        Assert.AreEqual(VerificationStatus.Unknown, token.IdentityCheck.VerificationStatus);
        Assert.HasCount(1, token.DomainEvents!.OfType<CredentialCheckRequestedDomainEvent>());
    }

    [TestMethod]
    public void RecordingItsIssuersAnswer_SaysWhoItIs_AndAnnouncesOnlyAChange()
    {
        var key = Holding(new AwsAccessKeyIdentity("AKIAEXAMPLE"), Secret());
        key.ClearDomainEvents();

        key.RecordIdentityVerification(VerificationStatus.Reachable, "Authenticated.", "arn:aws:iam::1:user/ci", DateTimeOffset.UtcNow);
        key.RecordIdentityVerification(VerificationStatus.Reachable, "Authenticated.", "arn:aws:iam::1:user/ci", DateTimeOffset.UtcNow);

        Assert.AreEqual("arn:aws:iam::1:user/ci", key.IdentityCheck.AuthenticatedAs);
        Assert.IsFalse(key.IdentityCheck.IsCheckPending);
        var changed = key.DomainEvents!.OfType<CredentialVerificationChangedDomainEvent>().Single();
        Assert.AreEqual(CredentialVerificationChangedDomainEvent.OwnCheck, changed.Purpose);
    }

    // Why: who it was is a fact about the old secret; shown beside a new one, it would name somebody else's account.
    [TestMethod]
    public void Rotating_ForgetsWhoItWas_AndAsksAgain()
    {
        var key = Holding(new AwsAccessKeyIdentity("AKIAEXAMPLE"), Secret());
        key.RecordIdentityVerification(VerificationStatus.Reachable, "Authenticated.", "arn:aws:iam::1:user/ci", DateTimeOffset.UtcNow);

        key.Rotate(new AwsAccessKeyIdentity("AKIANEWKEY"), Secret(), null);

        Assert.AreEqual(VerificationStatus.Unknown, key.IdentityCheck.VerificationStatus);
        Assert.IsNull(key.IdentityCheck.AuthenticatedAs);
        Assert.IsTrue(key.IdentityCheck.IsCheckPending);
    }

    // Why: each type says where it was issued, because that is where its own check goes; one that could not say would
    // only ever be checked through its uses.
    [TestMethod]
    [DataRow(CredentialType.HttpsToken, "host that issued it")]
    [DataRow(CredentialType.SshKey, "host it authenticates to")]
    [DataRow(CredentialType.OktaToken, "its organisation")]
    [DataRow(CredentialType.KubeToken, "API server that issued it")]
    public void ATypeThatCannotSayWhereItWasIssued_IsRefused(CredentialType type, string expected)
    {
        var build = () => CredentialIdentity.For(
            type, username: "bot", hostKeyFingerprint: GitHubHostKey, clientCertificate: "-----BEGIN CERTIFICATE-----");

        Assert.Contains(expected, Assert.ThrowsExactly<OrchestratorDomainException>(build).Message);
    }

    // Why: where the issuer has one public endpoint everyone uses, as GitHub's API does, an empty field is that one —
    // and still says where the check goes, so the common case is never the one that has to be spelled out.
    [TestMethod]
    [DataRow(CredentialType.GitHubApp, "https://api.github.com")]
    [DataRow(CredentialType.GitLabToken, "https://gitlab.com")]
    [DataRow(CredentialType.EntraApp, "https://login.microsoftonline.com/contoso")]
    [DataRow(CredentialType.AwsAccessKey, "https://sts.amazonaws.com")]
    [DataRow(CredentialType.AwsRole, "https://sts.amazonaws.com")]
    [DataRow(CredentialType.AwsAmbient, "https://sts.amazonaws.com")]
    public void AnIssuerWithAPublicEndpoint_IsAskedThere_WhenNoneIsGiven(CredentialType type, string expected) =>
        Assert.AreEqual(expected, CredentialIdentity.For(
            type, username: "AKIAEXAMPLE", appId: "1", tenantId: "contoso",
            roleArn: "arn:aws:iam::123456789012:role/deployer").Issuer);

    [TestMethod]
    public void AnSshHostThatIsNotOne_IsRefused() =>
        Assert.Contains("not an SSH host", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => new SshKeyIdentity(user: null, "git@github.com", GitHubHostKey)).Message);

    [TestMethod]
    public void ATargetsCredential_OpensNoSource()
    {
        var key = Holding(new AwsAccessKeyIdentity("AKIAEXAMPLE"), Secret());

        var open = () => key.ReplaceSourceAccess(BlueprintArtifactSourceType.Git, ["https://github.com/acme"], null);

        Assert.Contains("reaches execution targets", Assert.ThrowsExactly<OrchestratorDomainException>(open).Message);
    }

    // Why: notifications are posted with a Slack app's token; marked on anything else, the platform would hand a git
    // token to Slack with every post.
    [TestMethod]
    public void PostingNotifications_IsASlackAppsUse_AndNothingElses()
    {
        var app = Credential.Declare("slack", QualifiedName.In("platform", "slack"), new SlackAppIdentity(), Guid.CreateVersion7(), null, null);
        app.Reconcile(app.Name, new SlackAppIdentity(), app.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), directory: false, notifications: true, false, null);

        Assert.IsTrue(app.Allows(CredentialPurpose.Notifications));
        Assert.AreEqual("https://slack.com/api", app.Identity.Issuer);

        var token = Credential.Declare("gitlab", QualifiedName.In("platform", "gitlab"), new GitLabTokenIdentity(), Guid.CreateVersion7(), null, null);

        Assert.Contains("SlackApp", Assert.ThrowsExactly<OrchestratorDomainException>(() => token.Reconcile(
            token.Name, new GitLabTokenIdentity(), token.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), directory: false, notifications: true, false, null)).Message);
    }

    // ── The Teams bot (ADR019) ──

    private const string BotAppId = "8F2C6B1E-3D4A-4F5B-9C7D-1E2F3A4B5C6D";
    private const string Tenant = "72F988BF-86F1-41AF-91AB-2D7CD011DB47";

    // Why: a channel's link names its tenant lower-case; kept as typed, a bot's own tenant would read as another
    // organisation's, and every channel added would be refused.
    [TestMethod]
    public void ATeamsBot_IsItsAppAndTenant_AsEntraWritesThem()
    {
        // When
        var bot = (TeamsBotIdentity)CredentialIdentity.For(CredentialType.TeamsBot, appId: $" {BotAppId} ", tenantId: Tenant);

        // Then
        Assert.AreEqual(BotAppId.ToLowerInvariant(), bot.AppId);
        Assert.AreEqual(Tenant.ToLowerInvariant(), bot.TenantId);
        Assert.AreEqual($"https://login.microsoftonline.com/{Tenant.ToLowerInvariant()}", bot.Issuer);
        Assert.AreEqual(CredentialProvider.Microsoft, bot.Provider);
        Assert.IsTrue(bot.HoldsSecret, "its Entra app's client secret is what it proves itself with");
        Assert.IsTrue(bot.CanNotify);
    }

    [TestMethod]
    [DataRow(null, Tenant, "app id")]
    [DataRow(BotAppId, null, "tenant")]
    [DataRow("lembos-bot", Tenant, "Application (client) ID")]
    [DataRow(BotAppId, "contoso.onmicrosoft.com", "Directory (tenant) ID")]
    public void ATeamsBotWithoutBothIds_IsRefused_SayingWhereEachIs(string? appId, string? tenantId, string expected) =>
        Assert.Contains(expected, Assert.ThrowsExactly<OrchestratorDomainException>(
            () => new TeamsBotIdentity(appId, tenantId)).Message);

    // Why: a Teams bot posts as a Slack app does, so it may be marked as posting; anything that cannot would have its
    // secret handed to Teams with every post.
    [TestMethod]
    public void PostingNotifications_IsATeamsBotsUse_Too()
    {
        var identity = new TeamsBotIdentity(BotAppId, Tenant);
        var bot = Credential.Declare("teams", QualifiedName.In("platform", "teams"), identity, Guid.CreateVersion7(), null, null);

        bot.Reconcile(bot.Name, identity, bot.OwnerId, null,
            new Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>>(), directory: false, notifications: true, false, null);

        Assert.IsTrue(bot.Allows(CredentialPurpose.Notifications));
        Assert.IsFalse(bot.CanReadDirectory, "it looks people up for a destination, but reads no directory");
    }

    // ── The mail relay (ADR019) ──

    private static readonly Dictionary<BlueprintArtifactSourceType, IReadOnlyList<string>> Opens = [];

    // Why: the platform's mail is sent through a relay's login; marked on anything else, a git token would be offered
    // to an SMTP server with every message.
    [TestMethod]
    public void SendingMail_IsARelaysUse_AndNothingElses()
    {
        var relay = Credential.Declare(
            "mail", QualifiedName.In("platform", "mail"), new SmtpRelayIdentity("smtp://mail.acme.com", username: "lembos"),
            Guid.CreateVersion7(), null, null);
        relay.Reconcile(relay.Name, relay.Identity, relay.OwnerId, null, Opens, directory: false, notifications: true, mail: true, null);

        Assert.IsTrue(relay.Allows(CredentialPurpose.Mail));
        Assert.IsTrue(relay.Allows(CredentialPurpose.Notifications), "a relay marked so offers email notifications");

        var token = Credential.Declare("gitlab", QualifiedName.In("platform", "gitlab"), new GitLabTokenIdentity(), Guid.CreateVersion7(), null, null);

        Assert.Contains("SmtpRelay", Assert.ThrowsExactly<OrchestratorDomainException>(() => token.Reconcile(
            token.Name, new GitLabTokenIdentity(), token.OwnerId, null, Opens, directory: false, notifications: false, mail: true, null)).Message);
    }

    [TestMethod]
    public void ARelay_IsReachedOverStartTls_OnTheSubmissionPortItNames_ByDefault()
    {
        var relay = new SmtpRelayIdentity(" smtp://Mail.Acme.com:587 ", username: "lembos");

        Assert.AreEqual("smtp://mail.acme.com:587", relay.Url);
        Assert.AreEqual(MailSecurity.StartTls, relay.Security);
        Assert.IsTrue(relay.HoldsSecret);
    }

    [TestMethod]
    public void AnSmtpsRelay_IsTlsFromTheFirstByte_WhateverElseIsSaid() =>
        Assert.AreEqual(MailSecurity.Tls, new SmtpRelayIdentity("smtps://mail.acme.com", MailSecurity.None).Security);

    // Why: SMTP's AUTH sends the password as base64, readable to anyone on the path; a relay that asks for a login is
    // one somebody else could then send through as this platform.
    [TestMethod]
    public void ALoginOverAHopInClear_IsRefused() =>
        Assert.Contains("clear", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => new SmtpRelayIdentity("smtp://mail.acme.com", MailSecurity.None, "lembos")).Message);

    // Why: a mail catcher, or a relay that trusts the network it is on, has no password to hold — asking for one would
    // make every local platform invent a secret.
    [TestMethod]
    public void ARelayWithoutALogin_HoldsNoSecret() =>
        Assert.IsFalse(new SmtpRelayIdentity("smtp://localhost:1025", MailSecurity.None).HoldsSecret);

    [TestMethod]
    [DataRow("https://mail.acme.com", "smtp://")]
    [DataRow("smtp://mail.acme.com", "StartTls, Tls, None")]
    public void ARelayWrittenWrong_IsRefused_SayingHowItIsWritten(string url, string expected) =>
        Assert.Contains(expected, Assert.ThrowsExactly<OrchestratorDomainException>(
            () => CredentialIdentity.For(CredentialType.SmtpRelay, url: url, security: url.StartsWith("smtp://") ? "Ssl" : null)).Message);

    // ── Signing keys (ADR020) ──

    [TestMethod]
    public void ASigningKey_IsForAWebhook_ByItsType()
    {
        // When
        var key = Of(new SigningKeyIdentity());

        // Then
        Assert.AreSequenceEqual([CredentialPurpose.Webhook], [.. key.Purposes]);
        Assert.IsFalse(key.Identity.CanNotify);
    }

    // Why: nothing answers for a signing key, so a check of one has nothing to ask. Said by the aggregate, the page offers
    // no check where the command would refuse it, and the two cannot disagree.
    [TestMethod]
    public void ASigningKey_CannotBeChecked_AndAskingIsRefused()
    {
        // Given
        var key = Of(new SigningKeyIdentity());
        var token = Of(new HttpsTokenIdentity("x-access-token", "https://github.com"));

        // When / Then
        Assert.IsFalse(key.CanBeChecked);
        Assert.IsTrue(token.CanBeChecked);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => key.RequestCheck(null));
        Assert.IsNull(key.IdentityCheck.CheckRequestedAt);
    }

    // Why: a receiver that has not taken the new key yet must go on accepting what arrives; the previous key signing
    // beside it for a day is what lets it change over.
    [TestMethod]
    public void RotatingASigningKey_KeepsThePreviousOneForADay()
    {
        // Given
        var key = SigningKey();
        var previous = Assert.IsInstanceOfType<PortalOrigin>(key.Origin).Secret!;
        var at = new DateTimeOffset(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

        // When
        key.Rotate(new ProtectedSecret("new-ciphertext", "test-purpose", at), at, null);

        // Then
        Assert.AreEqual("new-ciphertext", Assert.IsInstanceOfType<PortalOrigin>(key.Origin).Secret!.Ciphertext);
        Assert.AreEqual(new RetiringKey(previous, at + SigningKeyCredential.Overlap), key.Retiring);
        Assert.IsTrue(key.Retiring!.SignsAt(at + TimeSpan.FromHours(23)));
        Assert.IsFalse(key.Retiring.SignsAt(at + SigningKeyCredential.Overlap));
    }

    // Why: nothing issued a signing key, so a check could only ever answer Unknown — a credential page reading "not
    // known whether it works", with Check now beside it, for a key whose webhook already says.
    [TestMethod]
    public void ASigningKey_IsNeverPutToACheck()
    {
        // When
        var key = Of(new SigningKeyIdentity());

        // Then
        Assert.IsFalse(key.DomainEvents!.OfType<CredentialCheckRequestedDomainEvent>().Any());
        Assert.IsNull(key.IdentityCheck.CheckRequestedAt);
        Assert.Contains("test event", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => key.RequestCheck(null)).Message);
    }

    // Why: a key typed in on the credentials page would be one its webhook's page never showed, and replacing it there
    // would drop the overlap its receiver changes over in.
    [TestMethod]
    public void RotatingASigningKeyAsAnyOtherCredential_IsRefused() =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            SigningKey().Rotate(new SigningKeyIdentity(), Secret(), null));
}
