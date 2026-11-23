using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Lembos.Orchestrator.Infrastructure.Transcripts;

/// <summary>The handful of calls a transcript needs from wherever its files are kept.</summary>
/// <remarks>
/// Narrow, so a volume, a bucket and a container are the same store to everything above this. Keys are
/// slash-separated and built only from ids and numbers.
/// </remarks>
internal interface ITranscriptObjects
{
    /// <summary>What a reference to a transcript kept here starts with: <c>file</c>, <c>s3</c> or <c>azblob</c>.</summary>
    string Scheme { get; }

    /// <summary>
    /// Where new transcripts go: the bucket or the container, or empty for a volume, which has only one place.
    /// </summary>
    string Location { get; }

    /// <summary>What every transcript's folder starts with: the configured prefix, or nothing on a volume.</summary>
    string KeyPrefix { get; }

    /// <summary>Writes an object whole and replaces one at the same key, which makes every write idempotent.</summary>
    Task PutAsync(string key, byte[] content, CancellationToken ct);

    /// <param name="location">The location a transcript's reference names, which may be an older one.</param>
    /// <returns>Null where there is no such object.</returns>
    Task<byte[]?> GetAsync(string location, string key, CancellationToken ct);

    /// <summary>The keys under a prefix, in no fixed order.</summary>
    Task<IReadOnlyList<string>> ListAsync(string location, string prefix, CancellationToken ct);

    /// <summary>Removes everything under a prefix. An empty prefix is not an error.</summary>
    Task DeleteAsync(string location, string prefix, CancellationToken ct);
}

/// <summary>
/// Transcripts as files on a volume: the chart's <c>simple</c> mode, and a developer's machine. Every replica must
/// mount the same volume (ADR013).
/// </summary>
internal sealed class FileTranscriptObjects(string root) : ITranscriptObjects
{
    public string Scheme => "file";

    public string Location => string.Empty;

    public string KeyPrefix => string.Empty;

    public async Task PutAsync(string key, byte[] content, CancellationToken ct)
    {
        var path = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Written beside it and moved into place, so a reader never sees half a file and a write retried after a
        // crash replaces what the first left.
        var partial = $"{path}.{Guid.NewGuid():N}.partial";

        await File.WriteAllBytesAsync(partial, content, ct);
        File.Move(partial, path, overwrite: true);
    }

    public async Task<byte[]?> GetAsync(string location, string key, CancellationToken ct)
    {
        var path = PathOf(key);

        try
        {
            return await File.ReadAllBytesAsync(path, ct);
        }
        catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public Task<IReadOnlyList<string>> ListAsync(string location, string prefix, CancellationToken ct)
    {
        var directory = PathOf(prefix);

        IReadOnlyList<string> keys = Directory.Exists(directory)
            ? [
                .. Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                    .Where(path => !path.EndsWith(".partial", StringComparison.Ordinal))
                    .Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'))
            ]
            : [];

        return Task.FromResult(keys);
    }

    public Task DeleteAsync(string location, string prefix, CancellationToken ct)
    {
        var directory = PathOf(prefix);

        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);

        return Task.CompletedTask;
    }

    private string PathOf(string key) =>
        Path.Combine(root, key.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
}

/// <summary>
/// Transcripts in an S3-compatible bucket, the chart's <c>external</c> mode: S3, MinIO, Ceph, or Google Cloud
/// Storage's interoperability endpoint.
/// </summary>
internal sealed class S3TranscriptObjects : ITranscriptObjects, IDisposable
{
    private readonly AmazonS3Client _s3;

    public S3TranscriptObjects(S3TranscriptsConfig config)
    {
        var s3Config = new AmazonS3Config
        {
            // Path-style for the stores that serve no virtual-hosted names, which most self-hosted ones do not.
            ForcePathStyle = config.ForcePathStyle
        };

        // Reached the way the session broker reaches an execution target's account — a role, keys, or what the pod
        // runs as — through the same code, with none of a target's own.
        var access = config.Access();
        access.Point(s3Config);

        _s3 = new AmazonS3Client(access.Credentials(), s3Config);
        Location = config.Bucket;
        KeyPrefix = config.Prefix;
    }

    public string Scheme => "s3";

    public string Location { get; }

    public string KeyPrefix { get; }

    public async Task PutAsync(string key, byte[] content, CancellationToken ct)
    {
        using var body = new MemoryStream(content, writable: false);

        await _s3.PutObjectAsync(
            new PutObjectRequest
            {
                BucketName = Location,
                Key = key,
                InputStream = body,
                ContentType = "application/octet-stream"
            },
            ct);
    }

    public async Task<byte[]?> GetAsync(string location, string key, CancellationToken ct)
    {
        try
        {
            using var response = await _s3.GetObjectAsync(location, key, ct);
            using var content = new MemoryStream();

            await response.ResponseStream.CopyToAsync(content, ct);
            return content.ToArray();
        }
        catch (AmazonS3Exception missing) when (missing.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<string>> ListAsync(string location, string prefix, CancellationToken ct)
    {
        List<string> keys = [];
        string? token = null;

        do
        {
            var page = await _s3.ListObjectsV2Async(
                new ListObjectsV2Request { BucketName = location, Prefix = prefix, ContinuationToken = token }, ct);

            keys.AddRange((page.S3Objects ?? []).Select(item => item.Key));
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        }
        while (token is not null);

        return keys;
    }

    public async Task DeleteAsync(string location, string prefix, CancellationToken ct)
    {
        var keys = await ListAsync(location, prefix, ct);

        // A thousand at a time, which is as many as one request may name.
        foreach (var batch in keys.Chunk(1000))
        {
            var deleted = await _s3.DeleteObjectsAsync(
                new DeleteObjectsRequest
                {
                    BucketName = location,
                    Objects = [.. batch.Select(key => new KeyVersion { Key = key })]
                },
                ct);

            if (deleted.DeleteErrors is { Count: > 0 } errors)
            {
                throw new InvalidOperationException(
                    $"The bucket kept {errors.Count} of the transcript objects under '{prefix}' it was asked to delete: "
                    + errors[0].Message);
            }
        }
    }

    public void Dispose() => _s3.Dispose();
}

/// <summary>Transcripts in a container of an Azure storage account, the chart's <c>external</c> mode on Azure.</summary>
internal sealed class AzureBlobTranscriptObjects : ITranscriptObjects
{
    /// <summary>How many blobs a delete by prefix removes at once. A sealed step's chunks can number thousands.</summary>
    private const int ParallelDeletes = 16;

    private readonly BlobServiceClient _service;

    public AzureBlobTranscriptObjects(AzureBlobTranscriptsConfig config)
    {
        var serviceUrl = new Uri(config.ServiceUrl);

        _service = string.IsNullOrWhiteSpace(config.AccountKey)
            ? new BlobServiceClient(serviceUrl, ManagedIdentity(config.ClientId))
            : new BlobServiceClient(
                serviceUrl,
                // The builder reads the account from the host, or from the path for an emulator's address.
                new StorageSharedKeyCredential(new BlobUriBuilder(serviceUrl).AccountName, config.AccountKey));

        Location = config.Container;
        KeyPrefix = config.Prefix;
    }

    public string Scheme => "azblob";

    public string Location { get; }

    public string KeyPrefix { get; }

    public async Task PutAsync(string key, byte[] content, CancellationToken ct) =>
        await Container(Location)
            .GetBlobClient(key)
            .UploadAsync(BinaryData.FromBytes(content), overwrite: true, ct);

    public async Task<byte[]?> GetAsync(string location, string key, CancellationToken ct)
    {
        try
        {
            var download = await Container(location).GetBlobClient(key).DownloadContentAsync(ct);
            return download.Value.Content.ToArray();
        }
        catch (RequestFailedException missing) when (missing.Status == (int)HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<string>> ListAsync(string location, string prefix, CancellationToken ct)
    {
        List<string> keys = [];

        // The pages are fetched as the loop asks for them, so a long listing is read to its end.
        await foreach (var item in Container(location).GetBlobsAsync(new GetBlobsOptions { Prefix = prefix }, ct))
            keys.Add(item.Name);

        return keys;
    }

    public async Task DeleteAsync(string location, string prefix, CancellationToken ct)
    {
        var container = Container(location);
        var keys = await ListAsync(location, prefix, ct);

        await Parallel.ForEachAsync(
            keys,
            new ParallelOptions { MaxDegreeOfParallelism = ParallelDeletes, CancellationToken = ct },
            async (key, token) => await container
                .GetBlobClient(key)
                .DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: token));
    }

    private BlobContainerClient Container(string location) => _service.GetBlobContainerClient(location);

    /// <summary>
    /// The pod's managed identity: through AKS workload identity where AKS mounted its token file, and otherwise
    /// through the machine's own endpoint. This is how the Worker signs in as a target's managed identity too.
    /// </summary>
    private static TokenCredential ManagedIdentity(string clientId)
    {
        var attached = string.IsNullOrWhiteSpace(clientId) ? null : clientId;

        return Environment.GetEnvironmentVariable("AZURE_FEDERATED_TOKEN_FILE") is { Length: > 0 }
            ? new WorkloadIdentityCredential(new WorkloadIdentityCredentialOptions
            {
                ClientId = attached ?? Environment.GetEnvironmentVariable("AZURE_CLIENT_ID")
            })
            : new ManagedIdentityCredential(attached is null
                ? ManagedIdentityId.SystemAssigned
                : ManagedIdentityId.FromUserAssignedClientId(attached));
    }
}
