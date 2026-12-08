using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Execution.Sessions;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>
/// What the Orchestrator issues, read as the record it is: a session per material, an access per transport (ADR011,
/// ADR018).
/// </summary>
[TestClass]
public class IssuedMaterialTests
{
    private static readonly DateTimeOffset Later = DateTimeOffset.UtcNow.AddHours(1);

    // Why: the ambient identity issues no keys on purpose — this worker's own identity is the credential. Read as a
    // session that failed, an account reached that way could be checked and never deployed to; read with keys from
    // somewhere else, it would reach an account nobody pointed it at.
    [TestMethod]
    public void AnAwsSessionWithNoKeys_IsTheAmbientIdentity_WithItsRegionAndEmulator()
    {
        // Given
        var issued = new IssueExecutionTargetSession_IssueExecutionTargetSession_ExecutionTargetSession_AwsSession(
            Later, keys: null, "us-gov-west-1", "https://floci.invalid:4566", usePathStyle: true);

        // When
        var session = Assert.IsInstanceOfType<AwsSession>(IssuedSession.From(issued));

        // Then
        Assert.IsNull(session.Keys);
        Assert.AreEqual("us-gov-west-1", session.DefaultRegion);
        Assert.AreEqual("https://floci.invalid:4566", session.EmulatorUrl);
        Assert.IsTrue(session.UsePathStyle);
        Assert.AreEqual(Later, session.ExpiresAt);
    }

    // Why: a cluster reached with a client certificate carries the certificate and its key, and how its server is
    // verified; one dropped on the way would leave helm with a kubeconfig the cluster refuses.
    [TestMethod]
    public void AClientCertificateSession_KeepsTheCertificateItsKeyAndHowTheServerIsVerified()
    {
        // Given
        var issued = new IssueExecutionTargetSession_IssueExecutionTargetSession_ExecutionTargetSession_KubeClientCertificateSession(
            Later, "https://cluster.invalid:6443", "Q0E=", skipsServerVerification: false, "payments", "CERT", "KEY");

        // When
        var session = Assert.IsInstanceOfType<KubeClientCertificateSession>(IssuedSession.From(issued));

        // Then
        Assert.AreEqual("https://cluster.invalid:6443", session.Host);
        Assert.AreEqual("Q0E=", session.CertificateAuthority);
        Assert.IsFalse(session.SkipsServerVerification);
        Assert.AreEqual("payments", session.Namespace);
        Assert.AreEqual(("CERT", "KEY"), (session.Certificate, session.Key));
    }

    // Why: a fetch used to guess its transport from which fields were set — SSH where a private key was there. The
    // access now says it, so an SSH key is presented over SSH as its own user, and a token over HTTPS.
    [TestMethod]
    public void AFetchPresents_AnSshKeyOverSsh_AndATokenOverHttps()
    {
        // Given
        var ssh = new IssueSourceCredential_IssueSourceCredential_CredentialAccess_SshKeyAccess(
            Guid.CreateVersion7(), "platform/deploy-key", "SshKey", "SourceAccess", "deploy", "PRIVATE", null, "SHA256:abc", "Git");
        var token = new IssueSourceCredential_IssueSourceCredential_CredentialAccess_TokenAccess(
            Guid.CreateVersion7(), "platform/app", "GitHubApp", "SourceAccess", "ghs_minted", null, "Git", Later);

        // When
        var overSsh = ArtifactAccess.ToCredential(ssh);
        var overHttps = ArtifactAccess.ToCredential(token);

        // Then
        var key = Assert.IsInstanceOfType<SshArtifactCredential>(overSsh);
        Assert.AreEqual("deploy", key.Username);
        Assert.AreEqual(new HttpsArtifactCredential("x-access-token", "ghs_minted"), overHttps);
        Assert.AreEqual("Git", ArtifactAccess.SourceTypeOf(ssh));
    }
}
