using System.Net;
using Amazon.S3;
using Amazon.S3.Model;

namespace Lembos.Orchestrator.Infrastructure.Transcripts;

/// <summary>The handful of calls a transcript needs from wherever its files are kept.</summary>
/// <remarks>
/// Narrow, so a volume and a bucket are the same store to everything above this. Keys are slash-separated and built
/// only from ids and numbers.
/// </remarks>
internal interface ITranscriptObjects
{
    /// <summary>What a reference to a transcript kept here starts with: <c>file</c> or <c>s3</c>.</summary>
    string Scheme { get; }

    /// <summary>Where new transcripts go: the bucket, or empty for a volume, which has only one place.</summary>
    string Location { get; }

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
    }

    public string Scheme => "s3";

    public string Location { get; }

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
