using System.Text;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// One step's transcript as a page shows it: what the store had when the page read it, and what the live stream
/// carried after that (ADR013).
/// </summary>
/// <remarks>
/// The stream is opened first and the store is read second, so the two overlap instead of leaving a gap. The read
/// names the last chunk it covers, and a live chunk at or before that chunk is already in what was read. Live chunks
/// that arrive before the read are held until the read completes, and are joined by the same rule.
/// </remarks>
public sealed class TranscriptJoin
{
    private readonly StringBuilder _text = new();
    private readonly List<ExecutionLogChunk> _held = [];

    /// <summary>The last chunk shown, by attempt and sequence: the read's own, then each live one appended.</summary>
    private (int Attempt, int Sequence)? _last;

    private bool _read;

    public string Text => _text.ToString();

    /// <summary>
    /// The number of the first line of <see cref="Text"/>, when only the end of a long transcript was read.
    /// </summary>
    public long? FirstLine { get; private set; }

    /// <summary>Whether the store has been read. Until then, live chunks are only held.</summary>
    public bool WasRead => _read;

    /// <summary>Whether what was read is the step's finished transcript, which nothing live will add to.</summary>
    public bool IsComplete { get; private set; }

    /// <summary>Takes what the store had, then whatever live chunks arrived while it was being read.</summary>
    /// <param name="through">The last chunk the read covers; null for a finished transcript or an empty one.</param>
    public void Read(string text, long? firstLine, (int Attempt, int Sequence)? through, bool isComplete)
    {
        _text.Clear().Append(text);
        FirstLine = firstLine;
        IsComplete = isComplete;
        _last = through;
        _read = true;

        foreach (var chunk in _held.OrderBy(chunk => chunk.Attempt).ThenBy(chunk => chunk.Sequence))
            Append(chunk);

        _held.Clear();
    }

    /// <summary>Holds live chunks again until the store is read again, and shows what it has in the meantime.</summary>
    /// <remarks>
    /// This is for a stream that dropped and was opened again. What the run printed while the stream was down reached
    /// no page and is only in the store. The next read replaces what is shown, and the chunks held since then join it
    /// by the usual rule.
    /// </remarks>
    public void ReadAgain() => _read = false;

    /// <summary>Takes one live chunk, unless what was read already holds it.</summary>
    public void Live(ExecutionLogChunk chunk)
    {
        if (IsComplete || chunk.Text.Length == 0)
            return;

        if (!_read)
        {
            _held.Add(chunk);
            return;
        }

        Append(chunk);
    }

    private void Append(ExecutionLogChunk chunk)
    {
        if (_last is { } last && (chunk.Attempt, chunk.Sequence).CompareTo(last) <= 0)
            return;

        _text.Append(chunk.Text);
        _last = (chunk.Attempt, chunk.Sequence);
    }
}
