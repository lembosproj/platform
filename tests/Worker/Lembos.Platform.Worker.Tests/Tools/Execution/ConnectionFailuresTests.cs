using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Tools.Execution;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

/// <summary>
/// What a run's failure says about the connection it used. A status set wrongly is worse than one not set, so the
/// cases here are as much about what is left alone as about what is recorded.
/// </summary>
[TestClass]
public class ConnectionFailuresTests
{
    [TestMethod]
    [DataRow("Error: configuring Terraform AWS Provider: InvalidClientTokenId: The security token included in the request is invalid.", VerificationStatus.Unauthorized)]
    [DataRow("error: You must be logged in to the server (the server has asked for the client to provide credentials)", VerificationStatus.Unauthorized)]
    [DataRow("Error: creating S3 Bucket: AccessDenied: Access Denied", VerificationStatus.Misconfigured)]
    [DataRow("Error: Kubernetes cluster unreachable: Get \"https://10.0.0.1/version\": dial tcp 10.0.0.1:443: i/o timeout", VerificationStatus.Unreachable)]
    [DataRow("x509: certificate signed by unknown authority", VerificationStatus.Misconfigured)]
    public void AConnectionFailure_IsTheTargets(string transcript, VerificationStatus expected)
    {
        Assert.AreEqual(expected, ConnectionFailures.OfTarget($"terraform plan failed.\n{transcript}")?.Status);
    }

    // Why: the artifact is fetched inside the same step that reaches the target. A repository refusing a token
    // must not be recorded as the cloud account refusing a session.
    [TestMethod]
    [DataRow("too many redirects or authentication replays")]
    [DataRow("remote authentication required but no callback set")]
    [DataRow("Error: Invalid value for variable \"region\"")]
    public void AnythingElse_LeavesTheTargetAlone(string transcript)
    {
        Assert.IsNull(ConnectionFailures.OfTarget(transcript));
    }

    [TestMethod]
    public void ARefusedFetch_IsTheCredentials()
    {
        Assert.AreEqual(
            VerificationStatus.Unauthorized,
            ConnectionFailures.OfCredential("too many redirects or authentication replays")?.Status);
    }

    // Why: a host that did not answer, or a tag that does not exist, says nothing about the credential presented.
    [TestMethod]
    [DataRow("failed to resolve address for github.com")]
    [DataRow("'v9.9.9' is not a tag, branch or commit in https://github.com/acme/infra.")]
    public void AFetchThatFailedForAnotherReason_LeavesTheCredentialAlone(string message)
    {
        Assert.IsNull(ConnectionFailures.OfCredential(message));
    }
}
