using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Microsoft.Extensions.Logging;

namespace Lembos.Orchestrator.Infrastructure.Transcripts;

/// <summary>
/// Step transcripts as encrypted files, on a volume or in a bucket, with the same layout in both (ADR013).
/// </summary>
internal sealed class TranscriptStore(
    ITranscriptObjects objects,
    TranscriptProtector protector,
    TranscriptsConfig config,
    ILogger<TranscriptStore> logger) : ITranscriptStore
{
    /// <summary>
    /// A segment's size before encryption. It is written into each reference, so a transcript stays readable after
    /// this value changes.
    /// </summary>
    /// <remarks>A reader who opens the end of a long apply fetches one or two segments.</remarks>
    internal const int SegmentBytes = 1024 * 1024;

    private const string Chunks = "chunks/";
    private const string Segments = "segments/";
    private const string Sealed = "sealed";

    public async Task AppendAsync(TranscriptChunk chunk, CancellationToken ct = default)
    {
        var text = Encoding.UTF8.GetBytes(chunk.Text);

        await objects.PutAsync(
            ChunkKey(Folder(chunk.StepId), chunk.Attempt, chunk.Sequence, text),
            protector.Protect(text),
            ct);
    }

    public async Task<TranscriptSeal?> SealAsync(Guid stepId, string? fallback, CancellationToken ct = default)
    {
        var folder = Folder(stepId);

        // Already sealed by a close whose command then failed: the same seal, rather than a second set of segments.
        if (await objects.GetAsync(objects.Location, folder + Sealed, ct) is { } written)
            return Reference(folder, JsonSerializer.Deserialize<Manifest>(written)!);

        var text = await ReadAllAsync(folder, ct);

        if (text.Length == 0)
        {
            if (string.IsNullOrEmpty(fallback))
                return null;

            text = Encoding.UTF8.GetBytes(fallback);
        }

        var manifest = new Manifest(
            text.LongLength,
            TranscriptText.Lines(TranscriptText.Newlines(text), TranscriptText.EndsOpen(text)),
            $"sha256:{Convert.ToHexStringLower(SHA256.HashData(text))}",
            SegmentBytes);

        try
        {
            for (var segment = 0; segment * (long)SegmentBytes < text.Length; segment++)
            {
                var from = segment * SegmentBytes;
                var to = Math.Min(text.Length, from + SegmentBytes);

                await objects.PutAsync(SegmentKey(folder, segment), protector.Protect(text[from..to]), ct);
            }

            await objects.PutAsync(folder + Sealed, JsonSerializer.SerializeToUtf8Bytes(manifest), ct);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // The step closes without a seal rather than not at all: a step that could not be closed leaves finished
            // work looking as if it were still going. Its chunks stay where they are, and are read as they are.
            logger.LogWarning(
                failure,
                "Could not seal the transcript of step {StepId} in {Scheme} storage; its chunks are kept as they arrived.",
                stepId, objects.Scheme);

            return null;
        }

        try
        {
            await objects.DeleteAsync(objects.Location, folder + Chunks, ct);
        }
        catch (Exception failure) when (failure is not OperationCanceledException)
        {
            // Sealed all the same; the chunks are only taking room until the step's folder is discarded.
            logger.LogWarning(failure, "Could not remove the chunks of step {StepId} after sealing it.", stepId);
        }

        return Reference(folder, manifest);
    }

    public async Task<TranscriptSlice> ReadAsync(
        Guid stepId,
        TranscriptSeal? transcript,
        long? offset,
        int length,
        CancellationToken ct = default) =>
        transcript is null
            ? await ReadChunksAsync(Folder(stepId), offset, length, ct)
            : await ReadSegmentsAsync(transcript, offset, length, ct);

    public Task<TranscriptExcerpt> ExcerptAsync(
        Guid stepId,
        TranscriptSeal transcript,
        CancellationToken ct = default) =>
        TranscriptText.ExcerptAsync(this, stepId, transcript, ct);

    public async Task DiscardAsync(Guid stepId, string? reference, CancellationToken ct = default)
    {
        var folder = Folder(stepId);

        await objects.DeleteAsync(objects.Location, folder, ct);

        // Sealed somewhere other than where this store writes now — another bucket, before it changed.
        if (reference is not null && Parse(reference) is var (scheme, location, prefix, _)
            && scheme == objects.Scheme && (location != objects.Location || prefix != folder))
        {
            await objects.DeleteAsync(location, prefix, ct);
        }
    }

    // ── Reading ──

    private async Task<TranscriptSlice> ReadChunksAsync(string folder, long? offset, int length, CancellationToken ct)
    {
        var index = await IndexAsync(folder, ct);

        var totalBytes = index.Sum(chunk => chunk.Bytes);
        var totalLines = TranscriptText.Lines(index.Sum(chunk => chunk.Newlines), index.Count > 0 && index[^1].EndsOpen);

        // What the read covers, so a reader takes what follows from the live stream.
        var through = index.Count > 0 ? new TranscriptPosition(index[^1].Attempt, index[^1].Sequence) : null;

        var (start, end) = TranscriptText.Range(totalBytes, offset, length);

        using var window = new MemoryStream();
        var position = 0L;
        var windowStart = -1L;

        foreach (var chunk in index)
        {
            var next = position + chunk.Bytes;

            if (next > start && position < end)
            {
                if (windowStart < 0)
                    windowStart = position;

                window.Write(await DecryptAsync(objects.Location, chunk.Key, ct));
            }

            position = next;
        }

        var bytes = windowStart < 0
            ? []
            : window.GetBuffer().AsSpan((int)(start - windowStart), (int)(end - start));

        return TranscriptText.Slice(bytes, start, totalBytes, totalLines, offset is null, isComplete: false, through);
    }

    private async Task<TranscriptSlice> ReadSegmentsAsync(
        TranscriptSeal transcript,
        long? offset,
        int length,
        CancellationToken ct)
    {
        var (scheme, location, folder, segmentBytes) = Parse(transcript.Reference);

        if (scheme != objects.Scheme)
        {
            throw new InvalidOperationException(
                $"The transcript at '{transcript.Reference}' is kept in {scheme} storage, which this Orchestrator is "
                + $"not configured to read: it keeps transcripts in {objects.Scheme} storage.");
        }

        var (start, end) = TranscriptText.Range(transcript.Bytes, offset, length);

        if (start == end)
            return TranscriptText.Slice([], start, transcript.Bytes, transcript.Lines, offset is null, true, null);

        var first = start / segmentBytes;
        var last = (end - 1) / segmentBytes;

        using var window = new MemoryStream();

        for (var segment = first; segment <= last; segment++)
            window.Write(await DecryptAsync(location, SegmentKey(folder, segment), ct));

        var bytes = window.GetBuffer().AsSpan((int)(start - first * segmentBytes), (int)(end - start));

        return TranscriptText.Slice(bytes, start, transcript.Bytes, transcript.Lines, offset is null, true, null);
    }

    private async Task<byte[]> ReadAllAsync(string folder, CancellationToken ct)
    {
        using var text = new MemoryStream();

        foreach (var chunk in await IndexAsync(folder, ct))
            text.Write(await DecryptAsync(objects.Location, chunk.Key, ct));

        return text.ToArray();
    }

    private async Task<byte[]> DecryptAsync(string location, string key, CancellationToken ct) =>
        protector.Unprotect(
            await objects.GetAsync(location, key, ct)
            ?? throw new InvalidOperationException($"The transcript file '{key}' is missing."));

    /// <summary>A step's chunks in the order they were printed, read from their names alone.</summary>
    private async Task<IReadOnlyList<ChunkName>> IndexAsync(string folder, CancellationToken ct) =>
    [
        .. (await objects.ListAsync(objects.Location, folder + Chunks, ct))
            .Select(ChunkName.Parse)
            .OfType<ChunkName>()
            // One per attempt and sequence, should a resend ever differ from the first.
            .DistinctBy(chunk => (chunk.Attempt, chunk.Sequence))
            .OrderBy(chunk => chunk.Attempt)
            .ThenBy(chunk => chunk.Sequence)
    ];

    // ── Names ──

    /// <summary>A step's folder: under the configured prefix in a bucket, at the root of a volume.</summary>
    private string Folder(Guid stepId) =>
        $"{(objects.Scheme == "s3" ? config.S3.Prefix : string.Empty)}{stepId:N}/";

    private static string ChunkKey(string folder, int attempt, int sequence, byte[] text) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{folder}{Chunks}{attempt:D6}-{sequence:D9}-{text.Length}-{TranscriptText.Newlines(text)}-"
            + $"{(TranscriptText.EndsOpen(text) ? 1 : 0)}");

    private static string SegmentKey(string folder, long segment) =>
        string.Create(CultureInfo.InvariantCulture, $"{folder}{Segments}{segment:D6}");

    private TranscriptSeal Reference(string folder, Manifest manifest) =>
        new(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{objects.Scheme}:{objects.Location}/{folder}#{manifest.SegmentBytes}"),
            manifest.Bytes,
            manifest.Lines,
            manifest.Digest);

    /// <summary><c>{scheme}:{location}/{folder}#{segment bytes}</c>, as <see cref="Reference"/> writes it.</summary>
    internal static (string Scheme, string Location, string Folder, long SegmentBytes) Parse(string reference)
    {
        var colon = reference.IndexOf(':');
        var slash = colon < 0 ? -1 : reference.IndexOf('/', colon + 1);
        var hash = reference.LastIndexOf('#');

        if (colon <= 0 || slash < 0 || hash < slash
            || !long.TryParse(reference[(hash + 1)..], CultureInfo.InvariantCulture, out var segmentBytes)
            || segmentBytes <= 0)
        {
            throw new InvalidOperationException($"'{reference}' is not a transcript reference this store wrote.");
        }

        return (reference[..colon], reference[(colon + 1)..slash], reference[(slash + 1)..hash], segmentBytes);
    }

    /// <summary>What the <c>sealed</c> file holds: the totals, unencrypted, and the segment size.</summary>
    private sealed record Manifest(long Bytes, long Lines, string Digest, long SegmentBytes);

    private sealed record ChunkName(string Key, int Attempt, int Sequence, long Bytes, long Newlines, bool EndsOpen)
    {
        public static ChunkName? Parse(string key)
        {
            var parts = key[(key.LastIndexOf('/') + 1)..].Split('-');

            return parts.Length == 5
                   && int.TryParse(parts[0], CultureInfo.InvariantCulture, out var attempt)
                   && int.TryParse(parts[1], CultureInfo.InvariantCulture, out var sequence)
                   && long.TryParse(parts[2], CultureInfo.InvariantCulture, out var bytes)
                   && long.TryParse(parts[3], CultureInfo.InvariantCulture, out var newlines)
                ? new ChunkName(key, attempt, sequence, bytes, newlines, parts[4] == "1")
                : null;
        }
    }
}
