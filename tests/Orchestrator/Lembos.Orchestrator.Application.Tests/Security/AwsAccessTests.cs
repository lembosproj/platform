using Amazon.Runtime;
using Amazon.S3;
using Lembos.Orchestrator.Infrastructure.Aws;
using Lembos.Orchestrator.Infrastructure.Transcripts;

namespace Lembos.Orchestrator.Application.Tests.Security;

/// <summary>
/// How the Orchestrator reaches an AWS API — the one description the session broker and the transcript bucket both
/// build clients from (ADR011, ADR013).
/// </summary>
[TestClass]
public class AwsAccessTests
{
    private static S3TranscriptsConfig Bucket(
        string accessKeyId = "",
        string roleArn = "",
        string externalId = "") => new()
        {
            Bucket = "lembos-transcripts",
            Region = "eu-west-1",
            AccessKeyId = accessKeyId,
            SecretAccessKey = accessKeyId.Length > 0 ? "secret" : string.Empty,
            RoleArn = roleArn,
            ExternalId = externalId
        };

    // Why: the three ways a deployment can give the bucket an identity have one reading each. A role named beside keys
    // is reached from those keys — taking the keys alone would write as the base user, and the bucket's policy would
    // refuse it, or worse, allow it.
    [TestMethod]
    public void TheBucketIsReachedByRole_ThenKeys_ThenThePodsOwnIdentity()
    {
        Assert.AreEqual(AwsAccessMethod.AssumeRole, Bucket(accessKeyId: "AKIA", roleArn: "arn:aws:iam::1:role/t").Access().Method);
        Assert.AreEqual(AwsAccessMethod.StaticKeys, Bucket(accessKeyId: "AKIA").Access().Method);
        Assert.AreEqual(AwsAccessMethod.Ambient, Bucket().Access().Method);
    }

    // Why: static keys are the credential; a role's are renewed by the SDK before they run out, so a client built
    // once at startup keeps working past STS's hour.
    [TestMethod]
    public void KeysAreTheCredential_AndARoleRenewsItself()
    {
        Assert.IsInstanceOfType<BasicAWSCredentials>(Bucket(accessKeyId: "AKIA").Access().Credentials());
        Assert.IsInstanceOfType<RefreshingAWSCredentials>(
            Bucket(roleArn: "arn:aws:iam::1:role/t").Access().Credentials());
    }

    // Why: an emulated account, or MinIO, has to be asked at its own endpoint — signing for a region all the same.
    // Pointed at AWS instead, the platform would authenticate in one place and write somewhere else. A region signs
    // for itself too: an endpoint from the environment, AWS_ENDPOINT_URL, would otherwise sign for its default region.
    [TestMethod]
    public void AnEndpointIsAskedThere_AndARegionOtherwise()
    {
        var emulated = new AmazonS3Config();
        new AwsAccess(AwsAccessMethod.Ambient, "lembos", EndpointUrl: "https://floci.invalid:4566").Point(emulated);

        var aws = new AmazonS3Config();
        new AwsAccess(AwsAccessMethod.Ambient, "lembos", Region: "eu-north-1").Point(aws);

        Assert.AreEqual("https://floci.invalid:4566", emulated.ServiceURL.TrimEnd('/'));
        Assert.AreEqual(AwsAccess.DefaultRegion, emulated.AuthenticationRegion);
        Assert.AreEqual("eu-north-1", aws.RegionEndpoint.SystemName);
        Assert.AreEqual("eu-north-1", aws.AuthenticationRegion);
    }

    // Why: an external ID is only sent when a role is assumed. Written without one, it would be ignored, and whoever
    // wrote it would believe the bucket was protected by a trust policy it never reached.
    [TestMethod]
    public void AnExternalIdWithoutARole_IsRefused()
    {
        var config = new TranscriptsConfig { Store = TranscriptsConfig.S3Store, S3 = Bucket(externalId: "x") };

        Assert.Contains(problem => problem.Contains("ExternalId", StringComparison.Ordinal), config.Validate());
    }

    [TestMethod]
    public async Task OnlyARoleCanBeAssumed()
    {
        var keys = Bucket(accessKeyId: "AKIA").Access();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => keys.AssumeAsync(TimeSpan.FromHours(1), CancellationToken.None));
    }
}
