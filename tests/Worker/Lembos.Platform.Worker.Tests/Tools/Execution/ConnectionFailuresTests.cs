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
    [DataRow("Error: retrieving account details: operation error STS: GetCallerIdentity, https response error StatusCode: 0, RequestID: , request send failed, Post \"https://sts.eu-west-1.amazonaws.com/\": tls: failed to verify certificate: x509: certificate signed by unknown authority", VerificationStatus.Misconfigured)]
    [DataRow("Error: operation error EC2: DescribeVpcs, https response error StatusCode: 0, RequestID: , request send failed, Post \"https://ec2.eu-west-1.amazonaws.com/\": dial tcp: lookup ec2.eu-west-1.amazonaws.com: no such host", VerificationStatus.Unreachable)]
    [DataRow("Error: Get \"https://10.0.0.1:6443/api/v1/namespaces/shop\": x509: certificate signed by unknown authority", VerificationStatus.Misconfigured)]
    [DataRow("Error: Post \"https://10.0.0.1:6443/apis/apps/v1/namespaces/shop/deployments\": dial tcp 10.0.0.1:6443: connect: connection refused", VerificationStatus.Unreachable)]
    [DataRow("Error: Get \"https://management.azure.com/subscriptions/0000/resourcegroups/shop?api-version=2021-04-01\": dial tcp: lookup management.azure.com: no such host", VerificationStatus.Unreachable)]
    [DataRow("Error: Post \"https://login.microsoftonline.com/0000/oauth2/v2.0/token\": x509: certificate signed by unknown authority", VerificationStatus.Misconfigured)]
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

    // Why: a module reaches hosts besides the target's API. A cluster's OIDC issuer that presents the wrong
    // certificate once marked the AWS account the cluster was built in as misconfigured, though the account had
    // answered every call of the same apply.
    [TestMethod]
    [DataRow("failed to fetch certificates from URL 'https': Get \"https://oidc.eks.eu-west-1.amazonaws.com:443/id/BA0B3308\": tls: failed to verify certificate: x509: certificate is valid for 744 names, but none matched oidc.eks.eu-west-1.amazonaws.com")]
    [DataRow("Error: Error making request: Get \"https://checkpoint.example.com/v1/status\": dial tcp: lookup checkpoint.example.com: no such host")]
    [DataRow("Error: Failed to download module: Get \"https://github.com/acme/infra/api/archive\": dial tcp 140.82.121.3:443: i/o timeout")]
    [DataRow("x509: certificate signed by unknown authority")]
    public void AFailureReachingAnotherHost_LeavesTheTargetAlone(string transcript)
    {
        Assert.IsNull(ConnectionFailures.OfTarget($"terraform apply failed.\n{transcript}"));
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
