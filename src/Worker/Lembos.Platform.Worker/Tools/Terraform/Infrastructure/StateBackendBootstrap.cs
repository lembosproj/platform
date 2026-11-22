using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// Creates the bucket and lock table that hold an instance's Terraform state, when the state is kept in S3 and they do
/// not exist yet.
/// </summary>
/// <remarks>
/// <b>The one piece of infrastructure Terraform cannot provision.</b> A module describes everything else the platform
/// builds, and state records it. State itself has nowhere to be recorded, so this class creates it directly and is
/// idempotent instead.
/// <para>
/// It goes in the destination account rather than a platform-owned one. So state shares the blast radius, retention and
/// access control of the resources it describes. And no single platform credential is ever able to read every connected
/// organization's infrastructure layout.
/// </para>
/// </remarks>
internal sealed class StateBackendBootstrap(ILogger<StateBackendBootstrap> logger)
{
    public async Task EnsureAsync(
        TargetConnection connection,
        S3StateBackend backend,
        AwsSession session,
        CancellationToken ct = default)
    {
        var awsCredentials = AwsClients.Credentials(session);

        await EnsureBucketAsync(connection, backend, awsCredentials, ct);

        if (backend.Lock is DynamoTableStateLock { Table: var table })
            await EnsureLockTableAsync(connection, backend, table, awsCredentials, ct);
    }

    private async Task EnsureBucketAsync(
        TargetConnection connection,
        S3StateBackend backend,
        AWSCredentials credentials,
        CancellationToken ct)
    {
        var config = new AmazonS3Config { ForcePathStyle = connection.UsePathStyle };
        AwsClients.Point(config, connection.EmulatorUrl, backend.Region);

        using var s3 = new AmazonS3Client(credentials, config);

        if (await Exists(s3, backend.BucketName, ct))
            return;

        logger.LogInformation("Creating state bucket {Bucket}", backend.BucketName);

        // In the backend's region, said as written: against an emulator the client has an address rather than a region,
        // so the client's region gives no constraint, and the SDK's region names turn eu-west-1 into the legacy EU. A
        // bucket asked for with no constraint, or the legacy one, is refused at a regional endpoint — except us-east-1,
        // which takes none at all.
        await s3.PutBucketAsync(
            new PutBucketRequest
            {
                BucketName = backend.BucketName,
                UseClientRegion = false,
                PutBucketConfiguration = backend.Region == UsEast1
                    ? null
                    : new PutBucketConfiguration { LocationConstraint = new BucketLocationConstraint(backend.Region) }
            },
            ct);

        // Versioning, because state is the record of what exists: an overwrite that goes wrong with no
        // previous version leaves resources running that nothing knows about.
        await s3.PutBucketVersioningAsync(
            new PutBucketVersioningRequest
            {
                BucketName = backend.BucketName,
                VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled }
            },
            ct);

        // State holds every attribute of every resource, including ones a module marked sensitive, so it
        // is encrypted at rest as a matter of course rather than on request.
        await s3.PutBucketEncryptionAsync(
            new PutBucketEncryptionRequest
            {
                BucketName = backend.BucketName,
                ServerSideEncryptionConfiguration = new ServerSideEncryptionConfiguration
                {
                    ServerSideEncryptionRules =
                    [
                        new ServerSideEncryptionRule
                        {
                            ServerSideEncryptionByDefault = new ServerSideEncryptionByDefault
                            {
                                ServerSideEncryptionAlgorithm = ServerSideEncryptionMethod.AES256
                            }
                        }
                    ]
                }
            },
            ct);
    }

    private async Task EnsureLockTableAsync(
        TargetConnection connection,
        S3StateBackend backend,
        string tableName,
        AWSCredentials credentials,
        CancellationToken ct)
    {
        var config = new AmazonDynamoDBConfig();
        AwsClients.Point(config, connection.EmulatorUrl, backend.Region);

        using var dynamo = new AmazonDynamoDBClient(credentials, config);

        try
        {
            await dynamo.DescribeTableAsync(tableName, ct);
            return;
        }
        catch (ResourceNotFoundException)
        {
            // The idempotent path: the table is missing, which is the only reason to carry on.
        }

        logger.LogInformation("Creating state lock table {Table}", tableName);

        // LockID is the key Terraform's S3 backend uses; it is not a choice the platform gets to make.
        await dynamo.CreateTableAsync(
            new CreateTableRequest
            {
                TableName = tableName,
                AttributeDefinitions = [new AttributeDefinition("LockID", ScalarAttributeType.S)],
                KeySchema = [new KeySchemaElement("LockID", KeyType.HASH)],
                BillingMode = BillingMode.PAY_PER_REQUEST
            },
            ct);
    }

    /// <summary>The one region where a bucket is made with no location constraint. It refuses one.</summary>
    private const string UsEast1 = "us-east-1";

    private static async Task<bool> Exists(IAmazonS3 s3, string bucket, CancellationToken ct)
    {
        try
        {
            await s3.GetBucketLocationAsync(bucket, ct);
            return true;
        }
        catch (AmazonS3Exception error) when (error.StatusCode is System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
    }
}
