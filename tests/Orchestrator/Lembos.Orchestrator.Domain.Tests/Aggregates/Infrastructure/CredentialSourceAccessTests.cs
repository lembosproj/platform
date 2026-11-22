using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// A credential's source access sends its secret to whatever its prefixes cover, so the rules here are about where a
/// secret goes: to the sources under its prefixes, at a path boundary, over the transport it speaks, and only from
/// the most specific credential.
/// </summary>
[TestClass]
public class CredentialSourceAccessTests
{
    private const string GitHubHostKey = "SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU";

    private static ProtectedSecret Secret() => new("ciphertext", "test-purpose", DateTimeOffset.UtcNow);

    private static Credential Opening(
        Credential credential,
        BlueprintArtifactSourceType sourceType,
        params string[] prefixes)
    {
        credential.ReplaceSourceAccess(sourceType, prefixes, null);
        return credential;
    }

    private static Credential Token(string name = "github-acme") =>
        Credential.Register(QualifiedName.In("platform", name), new HttpsTokenIdentity("x-access-token", "https://github.com"),
            Secret(), Guid.CreateVersion7(), null, null);

    private static Credential AppKey() =>
        Credential.Register(QualifiedName.In("platform", "github-app"), new GitHubAppIdentity("123456"),
            Secret(), Guid.CreateVersion7(), null, null);

    private static Credential DeployKey() =>
        Credential.Register(QualifiedName.In("platform", "deploy-key"),
            new SshKeyIdentity(user: null, "github.com", GitHubHostKey), Secret(), Guid.CreateVersion7(), null, null);

    private static Credential Https(params string[] prefixes) =>
        Opening(Token(), BlueprintArtifactSourceType.Git, prefixes.Length == 0 ? ["https://github.com/acme"] : prefixes);

    private static Credential App(params string[] prefixes) =>
        Opening(AppKey(), BlueprintArtifactSourceType.Git, prefixes);

    private static Credential Ssh(params string[] prefixes) =>
        Opening(DeployKey(), BlueprintArtifactSourceType.Git, prefixes);

    private static BlueprintArtifactSource Git(string location) =>
        new GitSource(location, "v1.0.0");

    private static bool Opens(Credential credential, BlueprintArtifactSource source) =>
        credential.MatchLength(source) is not null;

    // ── Where it is sent ──

    [TestMethod]
    [DataRow("https://github.com/acme/infra")]
    [DataRow("https://github.com/acme/infra.git")]
    [DataRow("https://GitHub.com/acme/infra/")]
    [DataRow("https://github.com/acme")]
    public void Opens_ASourceUnderThePrefix(string location)
    {
        Assert.IsTrue(Opens(Https(), Git(location)));
    }

    // Why: a plain string prefix would send acme's token to acme-evil — handed to a different organisation by
    // whoever registers the most similar name.
    [TestMethod]
    [DataRow("https://github.com/acme-evil/trap")]
    [DataRow("https://github.com/acmecorp/infra")]
    [DataRow("https://gitlab.com/acme/infra")]
    public void DoesNotOpen_ASourcePastAPathBoundary(string location)
    {
        Assert.IsFalse(Opens(Https(), Git(location)));
    }

    // Why: one GitHub App installed in several organisations is one credential, not one per organisation.
    [TestMethod]
    public void OneCredential_OpensEveryOrganisationItLists()
    {
        var app = App("https://github.com/acme", "https://github.com/acme-labs");

        Assert.IsTrue(Opens(app, Git("https://github.com/acme/infra")));
        Assert.IsTrue(Opens(app, Git("https://github.com/acme-labs/charts")));
        Assert.IsFalse(Opens(app, Git("https://github.com/other/charts")));
    }

    // Why: a token presented over HTTPS is useless to an SSH remote, and an SSH key to an HTTPS one — so each
    // opens only addresses written for its transport.
    [TestMethod]
    public void AnSshKey_OpensSshAddresses_InEitherForm_AndNoHttpsOnes()
    {
        var key = Ssh("git@github.com:acme");

        Assert.IsTrue(Opens(key, Git("git@github.com:acme/infra.git")));
        Assert.IsTrue(Opens(key, Git("ssh://git@github.com/acme/infra")));
        Assert.IsFalse(Opens(key, Git("https://github.com/acme/infra")));
        Assert.IsFalse(Opens(Https(), Git("git@github.com:acme/infra.git")));
    }

    // Why: one token commonly opens a git host and its registry, and each is matched only against its own sources.
    [TestMethod]
    public void OneToken_OpensAGitHostAndItsRegistry_EachByItsOwnPrefixes()
    {
        var token = Opening(Https(), BlueprintArtifactSourceType.Oci, "ghcr.io/acme");

        Assert.IsTrue(Opens(token, Git("https://github.com/acme/infra")));
        Assert.IsTrue(Opens(token, new OciSource("ghcr.io", "acme/postgres", "1.0.0")));
        Assert.IsFalse(Opens(token, new OciSource("ghcr.io", "acme-labs/postgres", "1.0.0")));
        Assert.HasCount(2, token.SourceAccess);
    }

    // Why: a credential for one repository inside organisations a shared one opens must change that repository and
    // nothing else.
    [TestMethod]
    public void MostSpecificFor_PrefersARepositoryCredential_OverTheSharedOne()
    {
        // Given
        var shared = App("https://github.com/acme", "https://github.com/acme-labs");
        var repository = Https("https://github.com/acme/secret-infra");

        // When
        var forRepository = Credential.MostSpecificFor([shared, repository], Git("https://github.com/acme/secret-infra.git"));
        var forSibling = Credential.MostSpecificFor([shared, repository], Git("https://github.com/acme/public-charts"));
        var forOtherOrganisation = Credential.MostSpecificFor([shared, repository], Git("https://github.com/acme-labs/charts"));

        // Then
        Assert.AreSame(repository, forRepository);
        Assert.AreSame(shared, forSibling);
        Assert.AreSame(shared, forOtherOrganisation);
    }

    [TestMethod]
    public void MostSpecificFor_NothingCovering_IsAnonymous()
    {
        Assert.IsNull(Credential.MostSpecificFor([Https()], Git("https://github.com/other/repo")));
    }

    // ── What it may open ──

    [TestMethod]
    public void AnHttpsCredentialWithAnSshPrefix_IsRefused()
    {
        var open = () => Https("git@github.com:acme");

        Assert.Contains("https", Assert.ThrowsExactly<OrchestratorDomainException>(open).Message);
    }

    [TestMethod]
    public void AnSshKeyWithAnHttpsPrefix_IsRefused()
    {
        var open = () => Ssh("https://github.com/acme");

        Assert.Contains("SSH", Assert.ThrowsExactly<OrchestratorDomainException>(open).Message);
    }

    // Why: a registry takes a username and a token, so an app's key there would open nothing it could ever fetch.
    [TestMethod]
    public void AGitHubAppOpeningARegistry_IsRefused()
    {
        var open = () => Opening(AppKey(), BlueprintArtifactSourceType.Oci, "ghcr.io/acme");

        Assert.Contains("OCI registry", Assert.ThrowsExactly<OrchestratorDomainException>(open).Message);
    }

    // Why: a prefix another of the same credential covers can never be more specific than its own credential, so
    // listing it suggests a distinction that does not exist.
    [TestMethod]
    public void APrefixItsOwnCredentialAlreadyCovers_IsRefused()
    {
        var open = () => Https("https://github.com/acme", "https://github.com/acme/infra");

        Assert.Contains("already covered", Assert.ThrowsExactly<OrchestratorDomainException>(open).Message);
    }

    [TestMethod]
    public void ThePrefixes_AreStoredNormalised()
    {
        Assert.AreSequenceEqual(
            ["ssh://git@github.com/acme"], [.. Ssh(" git@github.com:acme.git/ ").SourceAccess.Single().UrlPrefixes]);
    }

    // Why: the purpose is what a use asks for, and a credential that says it opens nothing must not be handed out
    // for it.
    [TestMethod]
    public void ACredentialAllowsSourceAccess_OnlyWhileItOpensSomething()
    {
        // Given
        var credential = Https();
        Assert.IsTrue(credential.Allows(CredentialPurpose.SourceAccess));

        // When
        credential.ReplaceSourceAccess(BlueprintArtifactSourceType.Git, [], null);

        // Then
        Assert.IsFalse(credential.Allows(CredentialPurpose.SourceAccess));
        Assert.IsEmpty(credential.SourceAccess);
        Assert.IsNull(credential.MatchLength(Git("https://github.com/acme/infra")));
    }

    // ── Checking it ──

    [TestMethod]
    public void Opening_AsksForACheck()
    {
        var credential = Https();

        Assert.IsTrue(credential.SourceAccess.Single().IsCheckPending);
        Assert.HasCount(1, credential.DomainEvents!.OfType<CredentialCheckRequestedDomainEvent>());
    }

    // Why: a credential that opens nothing yet is still asked of its issuer — a revoked token reads as revoked on its
    // own page before anything trips over it (ADR018).
    [TestMethod]
    public void RequestCheck_OnACredentialThatOpensNothing_StillAsksItsIssuer()
    {
        var credential = Token();
        credential.RecordIdentityVerification(VerificationStatus.Reachable, "accepted", "bot", DateTimeOffset.UtcNow);
        credential.ClearDomainEvents();

        credential.RequestCheck(null);

        Assert.IsTrue(credential.IdentityCheck.IsCheckPending);
        Assert.HasCount(1, credential.DomainEvents!.OfType<CredentialCheckRequestedDomainEvent>());
    }

    // Why: what was true of the old secret says nothing about the new one, and a stale "accepted" is the answer
    // somebody would rely on.
    [TestMethod]
    public void Rotate_ForgetsEveryAnswerAndAsksAgain()
    {
        // Given
        var credential = Opening(Https(), BlueprintArtifactSourceType.Oci, "ghcr.io/acme");
        foreach (var access in credential.SourceAccess)
            credential.RecordSourceAccessVerification(access.SourceType, VerificationStatus.Reachable, "accepted", DateTimeOffset.UtcNow);
        credential.ClearDomainEvents();

        // When
        credential.Rotate(new HttpsTokenIdentity("x-access-token", "https://github.com"), Secret(), null);

        // Then
        Assert.IsTrue(credential.SourceAccess.All(access => access.VerificationStatus == VerificationStatus.Unknown));
        Assert.IsTrue(credential.SourceAccess.All(access => access.IsCheckPending));
        Assert.HasCount(1, credential.DomainEvents!.OfType<CredentialCheckRequestedDomainEvent>());
    }

    [TestMethod]
    public void ReplaceSourceAccess_WithTheSamePrefixes_ChangesNothing()
    {
        // Given
        var credential = Https();
        credential.RecordSourceAccessVerification(BlueprintArtifactSourceType.Git, VerificationStatus.Reachable, "accepted", DateTimeOffset.UtcNow);
        credential.ClearDomainEvents();

        // When
        credential.ReplaceSourceAccess(BlueprintArtifactSourceType.Git, ["https://github.com/acme/"], null);

        // Then
        Assert.AreEqual(VerificationStatus.Reachable, credential.SourceAccess.Single().VerificationStatus);
        Assert.IsEmpty(credential.DomainEvents ?? []);
    }

    // Why: accepted for one set of repositories says nothing about another.
    [TestMethod]
    public void ReplaceSourceAccess_WithNewPrefixes_ForgetsTheAnswerAndAsksAgain()
    {
        // Given
        var credential = Https();
        credential.RecordSourceAccessVerification(BlueprintArtifactSourceType.Git, VerificationStatus.Reachable, "accepted", DateTimeOffset.UtcNow);
        credential.ClearDomainEvents();

        // When
        credential.ReplaceSourceAccess(BlueprintArtifactSourceType.Git, ["https://github.com/acme", "https://github.com/acme-labs"], null);

        // Then
        var access = credential.SourceAccess.Single();
        Assert.HasCount(2, access.UrlPrefixes);
        Assert.AreEqual(VerificationStatus.Unknown, access.VerificationStatus);
        Assert.IsTrue(access.IsCheckPending);
        Assert.HasCount(1, credential.DomainEvents!.OfType<CredentialSourceAccessChangedDomainEvent>());
    }

    [TestMethod]
    public void RecordVerification_AnnouncesOnlyAChange()
    {
        // Given
        var credential = Https();
        credential.RecordSourceAccessVerification(BlueprintArtifactSourceType.Git, VerificationStatus.Unauthorized, "refused", DateTimeOffset.UtcNow);
        credential.ClearDomainEvents();

        // When
        credential.RecordSourceAccessVerification(BlueprintArtifactSourceType.Git, VerificationStatus.Unauthorized, "refused again", DateTimeOffset.UtcNow);

        // Then
        var access = credential.SourceAccess.Single();
        Assert.IsFalse(access.IsCheckPending);
        Assert.AreEqual("refused again", access.VerificationMessage);
        Assert.IsEmpty(credential.DomainEvents ?? []);
    }

    // Why: a check of prefixes since removed is about sources nobody uses it for any more; recording it would bring
    // back an answer about nothing.
    [TestMethod]
    public void RecordVerification_ForATypeOfSourceItNoLongerOpens_IsDropped()
    {
        var credential = Https();

        credential.RecordSourceAccessVerification(BlueprintArtifactSourceType.Oci, VerificationStatus.Unauthorized, "refused", DateTimeOffset.UtcNow);

        Assert.HasCount(1, credential.SourceAccess);
        Assert.AreEqual(VerificationStatus.Unknown, credential.SourceAccess.Single().VerificationStatus);
    }

    // Why: an organisation's URL is not something a git server answers for, so the check is made against a
    // repository a blueprint actually fetches with this credential — and not one a more specific credential opens,
    // which would prove nothing about this one.
    [TestMethod]
    public void AddressToCheck_IsASourceThisCredentialIsUsedFor()
    {
        // Given
        var shared = App("https://github.com/acme");
        var repository = Https("https://github.com/acme/secret-infra");
        BlueprintArtifactSource[] candidates =
        [
            Git("https://github.com/acme/secret-infra"),
            Git("https://github.com/acme/charts.git")
        ];

        // When
        var (address, namedByBlueprint) = shared.AddressToCheck(BlueprintArtifactSourceType.Git, candidates, [shared, repository]);

        // Then
        Assert.AreEqual("https://github.com/acme/charts", address);
        Assert.IsTrue(namedByBlueprint);
    }

    [TestMethod]
    public void AddressToCheck_WithNoSourceUnderIt_IsAPrefix()
    {
        var credential = Https();

        Assert.AreEqual(
            ("https://github.com/acme", false),
            credential.AddressToCheck(BlueprintArtifactSourceType.Git, [], [credential]));
    }

    [TestMethod]
    [DataRow("https://github.com/acme/infra", "acme", "infra")]
    [DataRow("ssh://git@github.com/acme/infra", "acme", "infra")]
    [DataRow("https://github.com/acme", "acme", null)]
    public void OwnerAndRepository_AreReadFromTheAddress(string address, string owner, string? repository)
    {
        Assert.AreEqual((owner, repository), SourceAddress.OwnerAndRepository(address));
    }
}
