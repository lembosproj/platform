using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>One piece of a step's transcript, as the store keeps it.</summary>
/// <param name="Attempt">
/// Which attempt at the step printed it, counted by whatever ran it. Two attempts each count their chunks from one,
/// so this number keeps the second attempt's chunks apart from the first's.
/// </param>
/// <param name="Sequence">Where it sits in its attempt, counted from one.</param>
/// <param name="GroupExecutionId">The group execution that the step belongs to.</param>
public sealed record TranscriptChunk(Guid GroupExecutionId, Guid StepId, int Attempt, int Sequence, string Text);

/// <summary>How far a read of a running transcript got: the last chunk it covers.</summary>
/// <remarks>
/// It lets a reader join what it read from the store to the live stream, with no gap and no overlap. A chunk at or
/// before this position was in what it read, and a chunk after it was not.
/// </remarks>
public sealed record TranscriptPosition(int Attempt, int Sequence);

/// <summary>A range of a transcript, and how long the whole of it is.</summary>
/// <param name="Offset">
/// Where <paramref name="Text"/> starts, in bytes, after it was moved to the start of a character.
/// </param>
/// <param name="Length">How many bytes <paramref name="Text"/> is.</param>
/// <param name="FirstLine">
/// The number of the first line of <paramref name="Text"/>, counted from one, where the read knows it — a read
/// from the end, or from the start.
/// </param>
/// <param name="IsComplete">Whether the step has ended and this is the whole of what it will ever print.</param>
/// <param name="Through">For a running step, the last chunk the read covers. Null otherwise.</param>
public sealed record TranscriptSlice(
    long Offset,
    long Length,
    string Text,
    long TotalBytes,
    long TotalLines,
    long? FirstLine,
    bool IsComplete,
    TranscriptPosition? Through)
{
    public static TranscriptSlice Empty(bool isComplete) => new(0, 0, string.Empty, 0, 0, null, isComplete, null);
}

/// <summary>
/// Where step transcripts are kept: chunk by chunk while a step runs, as one object once it ends (ADR013).
/// </summary>
/// <remarks>
/// <b>Behind the Orchestrator, and only behind it</b> (ADR002). The Worker already sends every chunk here, so
/// keeping them needs no new path, only a destination. A Worker that wrote the store itself would be a second writer
/// of what a step did, and it would hold a storage credential on every pod.
/// <para>
/// <b>Not in the database.</b> A transcript is megabytes, written once and read rarely. Files on a volume, or objects
/// in a bucket, keep it out of the rows that every read of a workflow touches. So its writes cannot join a command's
/// unit of work. Instead, every one of them is idempotent. A command retried after its commit failed writes the same
/// files again, and a seal that already happened is found rather than repeated.
/// </para>
/// </remarks>
public interface ITranscriptStore
{
    /// <summary>
    /// Keeps a chunk, once: a chunk at an attempt and sequence the store already holds is not kept twice.
    /// </summary>
    /// <remarks>The caller decides whether the chunk's step takes output. The store keeps what it is given.</remarks>
    Task AppendAsync(TranscriptChunk chunk, CancellationToken ct = default);

    /// <summary>
    /// Makes what a step printed its finished transcript, and says where it is.
    /// </summary>
    /// <remarks>
    /// The chunks in attempt and sequence order are the transcript. <paramref name="fallback"/> is used only
    /// where no chunk printed anything — a phase whose tool streams nothing, a completion written without a
    /// phase, or a relay that never got through — so the step still says what happened.
    /// </remarks>
    /// <returns>
    /// Null where there was nothing at all to keep. Also null where the store would not take the sealed transcript, so
    /// the step still closes. Its chunks then stay where they are, and they are read as they are.
    /// </returns>
    Task<TranscriptSeal?> SealAsync(Guid stepId, string? fallback, CancellationToken ct = default);

    /// <summary>
    /// Reads a range of a step's transcript — the sealed object where <paramref name="transcript"/> is given, and
    /// what has arrived so far where it is not.
    /// </summary>
    /// <param name="transcript">The seal the step holds, whose totals say how long the object is.</param>
    /// <param name="offset">Where to start, in bytes. Null reads the last <paramref name="length"/> bytes.</param>
    Task<TranscriptSlice> ReadAsync(
        Guid stepId,
        TranscriptSeal? transcript,
        long? offset,
        int length,
        CancellationToken ct = default);

    /// <summary>The beginning and end of a sealed transcript, for the step to keep once the rest is gone.</summary>
    Task<TranscriptExcerpt> ExcerptAsync(Guid stepId, TranscriptSeal transcript, CancellationToken ct = default);

    /// <summary>
    /// Removes a step's transcript: its chunks, and the object that <paramref name="reference"/> names, where it names
    /// one. Nothing to remove is not an error.
    /// </summary>
    Task DiscardAsync(Guid stepId, string? reference, CancellationToken ct = default);
}

/// <summary>How long a finished transcript is kept before retention removes it.</summary>
/// <param name="KeptFor">The age, measured from when the step ended. Zero keeps every transcript.</param>
public sealed record TranscriptRetention(TimeSpan KeptFor) : RetentionAge(KeptFor)
{
    /// <summary>Keeps everything, which is what a host that says nothing about retention gets.</summary>
    public static readonly TranscriptRetention KeepForever = new(TimeSpan.Zero);
}
