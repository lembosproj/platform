using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Runtime;
using Amazon.S3;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Infrastructure.Transcripts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.IntegrationTests.Orchestrator;

/// <summary>
/// The transcript store's bucket backend against a real S3 API — the emulator the platform already runs — rather
/// than a fake of it (ADR013).
/// </summary>
/// <remarks>
/// What a fake cannot say: that a missing object reads as missing rather than as a failure, that listing a prefix
/// pages, and that a delete by prefix leaves nothing behind. Those are the three things the store leans on.
/// </remarks>
[TestClass]
public class S3TranscriptStoreTests
{
    public TestContext TestContext { get; set; } = null!;

    private const string AccessKey = "floci";

    private const string Keys = "keys";
    private const string Role = "role";

    private const string RoleName = "lembos-transcripts";

    private static S3TranscriptsConfig Bucket(string name, string reachedBy) => new()
    {
        Bucket = name,
        Prefix = "transcripts/",
        Region = "us-east-1",
        ServiceUrl = LembosApp.AwsEmulator.ToString(),
        ForcePathStyle = true,
        AccessKeyId = AccessKey,
        SecretAccessKey = AccessKey,
        // From the keys above, through the emulator's STS — a bucket in another account, as the role variant of a
        // deployment would reach it.
        RoleArn = reachedBy == Role ? $"arn:aws:iam::000000000000:role/{RoleName}" : string.Empty
    };

    /// <summary>
    /// The role a deployment's bucket account would hold: trusting the account the keys are in, and allowed to keep
    /// transcripts. The emulator refuses to assume a role that is not there or does not trust the caller, as AWS does.
    /// </summary>
    private async Task MakeTranscriptsRoleAsync()
    {
        using var iam = new AmazonIdentityManagementServiceClient(
            new BasicAWSCredentials(AccessKey, AccessKey),
            new AmazonIdentityManagementServiceConfig { ServiceURL = LembosApp.AwsEmulator.ToString() });

        try
        {
            await iam.CreateRoleAsync(new CreateRoleRequest
            {
                RoleName = RoleName,
                AssumeRolePolicyDocument = """
                    {"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"arn:aws:iam::000000000000:root"},"Action":"sts:AssumeRole"}]}
                    """
            }, TestContext.CancellationToken);
        }
        catch (EntityAlreadyExistsException)
        {
            // Made already in this run; its policy is put again below either way.
        }

        await iam.PutRolePolicyAsync(new PutRolePolicyRequest
        {
            RoleName = RoleName,
            PolicyName = "keep-transcripts",
            PolicyDocument = """
                {"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":["s3:GetObject","s3:PutObject","s3:DeleteObject","s3:ListBucket"],"Resource":["arn:aws:s3:::lembos-transcripts-*","arn:aws:s3:::lembos-transcripts-*/*"]}]}
                """
        }, TestContext.CancellationToken);
    }

    // Why: the whole external mode, both ways a deployment gives it an identity. A step's chunks go in while it runs,
    // become segments when it ends, read back by range from the end, and go entirely when retention lets them go.
    [TestMethod]
    [DataRow(Keys)]
    [DataRow(Role)]
    public async Task ATranscriptRoundTripsThroughABucket(string reachedBy)
    {
        // Given
        var name = $"lembos-transcripts-{Guid.NewGuid():N}"[..40];

        using (var admin = new AmazonS3Client(
                   new BasicAWSCredentials(AccessKey, AccessKey),
                   new AmazonS3Config { ServiceURL = LembosApp.AwsEmulator.ToString(), ForcePathStyle = true }))
        {
            await admin.PutBucketAsync(name, TestContext.CancellationToken);
        }

        if (reachedBy == Role)
            await MakeTranscriptsRoleAsync();

        var config = new TranscriptsConfig { Store = TranscriptsConfig.S3Store, S3 = Bucket(name, reachedBy) };
        using var objects = new S3TranscriptObjects(config.S3);

        var store = new TranscriptStore(
            objects,
            new TranscriptProtector(new EphemeralDataProtectionProvider()),
            config,
            NullLogger<TranscriptStore>.Instance);

        var groupExecutionId = Guid.CreateVersion7();
        var stepId = Guid.CreateVersion7();
        var ct = TestContext.CancellationToken;

        // When
        for (var sequence = 1; sequence <= 1200; sequence++)
            await store.AppendAsync(new TranscriptChunk(groupExecutionId, stepId, 1, sequence, $"line {sequence}\n"), ct);

        var running = await store.ReadAsync(stepId, null, null, 64, ct);
        var seal = await store.SealAsync(stepId, null, ct);

        // Then
        Assert.AreEqual(new TranscriptPosition(1, 1200), running.Through, "Listing stopped at the first page.");
        Assert.IsNotNull(seal);
        Assert.StartsWith($"s3:{name}/transcripts/", seal.Reference);
        Assert.AreEqual(1200, seal.Lines);

        var tail = await store.ReadAsync(stepId, seal, null, 32, ct);
        Assert.EndsWith("line 1200\n", tail.Text);
        Assert.AreEqual(1200, tail.FirstLine + tail.Text.Count(character => character == '\n') - 1);

        await store.DiscardAsync(stepId, seal.Reference, ct);

        Assert.IsEmpty(await objects.ListAsync(name, "transcripts/", ct));
    }
}
