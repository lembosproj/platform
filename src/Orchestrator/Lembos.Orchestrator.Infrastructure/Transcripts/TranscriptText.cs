using System.Text;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

namespace Lembos.Orchestrator.Infrastructure.Transcripts;

/// <summary>Byte ranges of a UTF-8 transcript, cut where a reader can use them.</summary>
/// <remarks>
/// A range is asked for in bytes, because that is what an object store serves. A byte offset can land inside a
/// character, so the slice moves its ends inward rather than return half of one.
/// </remarks>
internal static class TranscriptText
{
    // ── The excerpt retention keeps ──
    //
    // Enough of the beginning to say what ran, and more of the end, because that is where a failure explains
    // itself. Bounded in bytes as well as lines, so a transcript of one enormous line keeps a few kilobytes of it.

    private const int HeadLines = 40;
    private const int HeadBytes = 4 * 1024;
    private const int TailLines = 120;
    private const int TailBytes = 16 * 1024;

    public static int Newlines(ReadOnlySpan<byte> text) => text.Count((byte)'\n');

    public static bool EndsOpen(ReadOnlySpan<byte> text) => text.Length > 0 && text[^1] != (byte)'\n';

    /// <summary>Lines, counting a last one with no newline after it.</summary>
    public static long Lines(long newlines, bool endsOpen) => newlines + (endsOpen ? 1 : 0);

    public static long Lines(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return Lines(Newlines(bytes), EndsOpen(bytes));
    }

    /// <summary>The bytes a request names, clamped to the transcript: <c>[Start, End)</c>.</summary>
    public static (long Start, long End) Range(long total, long? offset, int length) =>
        offset is { } from
            ? (Math.Min(from, total), Math.Min(total, Math.Min(from, total) + length))
            : (Math.Max(0, total - length), total);

    /// <summary>
    /// Cuts a window read from <paramref name="start"/> to whole characters. For a read from the end, it also cuts to
    /// a whole first line, so the end of a long transcript does not start with half a line.
    /// </summary>
    public static TranscriptSlice Slice(
        ReadOnlySpan<byte> window,
        long start,
        long totalBytes,
        long totalLines,
        bool fromEnd,
        bool isComplete,
        TranscriptPosition? through)
    {
        var from = 0;

        // A character that began before the window is not in it.
        while (from < window.Length && IsContinuation(window[from]))
            from++;

        if (fromEnd && start > 0)
        {
            var newline = window[from..].IndexOf((byte)'\n');

            if (newline >= 0 && from + newline < window.Length - 1)
                from += newline + 1;
        }

        var to = WholeCharactersEnd(window, from);
        var bytes = window[from..to];

        long? firstLine = start + from == 0
            ? 1
            : fromEnd
                ? totalLines - Lines(Newlines(bytes), EndsOpen(bytes)) + 1
                : null;

        return new TranscriptSlice(
            start + from,
            bytes.Length,
            Encoding.UTF8.GetString(bytes),
            totalBytes,
            totalLines,
            firstLine,
            isComplete,
            through);
    }

    /// <summary>The beginning and end of a sealed transcript. A short one is kept whole, as its head.</summary>
    public static async Task<TranscriptExcerpt> ExcerptAsync(
        ITranscriptStore store,
        Guid stepId,
        TranscriptSeal transcript,
        CancellationToken ct)
    {
        if (transcript.Bytes <= HeadBytes + TailBytes)
        {
            var whole = await store.ReadAsync(stepId, transcript, 0, HeadBytes + TailBytes, ct);
            return new TranscriptExcerpt(whole.Text, string.Empty);
        }

        var head = await store.ReadAsync(stepId, transcript, 0, HeadBytes, ct);
        var tail = await store.ReadAsync(stepId, transcript, null, TailBytes, ct);
        var (first, last) = (FirstLines(head.Text, HeadLines), LastLines(tail.Text, TailLines));

        return new TranscriptExcerpt(first, last, Math.Max(0, transcript.Lines - Lines(first) - Lines(last)));
    }

    private static string FirstLines(string text, int count)
    {
        var end = 0;

        for (var line = 0; line < count; line++)
        {
            var newline = text.IndexOf('\n', end);

            if (newline < 0)
                return text;

            end = newline + 1;
        }

        return text[..end];
    }

    private static string LastLines(string text, int count)
    {
        // The last character is a line's end, not a line of its own.
        var start = text.Length - (text.EndsWith('\n') ? 1 : 0);

        for (var line = 0; line < count; line++)
        {
            var newline = start > 0 ? text.LastIndexOf('\n', start - 1) : -1;

            if (newline < 0)
                return text;

            start = newline;
        }

        return text[(start + 1)..];
    }

    private static bool IsContinuation(byte value) => (value & 0b1100_0000) == 0b1000_0000;

    /// <summary>Where the window's last whole character ends, cutting one it holds only the start of.</summary>
    private static int WholeCharactersEnd(ReadOnlySpan<byte> window, int from)
    {
        var lead = window.Length - 1;

        while (lead >= from && window.Length - lead < 4 && IsContinuation(window[lead]))
            lead--;

        if (lead < from)
            return window.Length;

        var length = window[lead] switch
        {
            < 0b1000_0000 => 1,
            >= 0b1111_0000 => 4,
            >= 0b1110_0000 => 3,
            >= 0b1100_0000 => 2,
            _ => 1
        };

        return window.Length - lead >= length ? window.Length : lead;
    }
}
