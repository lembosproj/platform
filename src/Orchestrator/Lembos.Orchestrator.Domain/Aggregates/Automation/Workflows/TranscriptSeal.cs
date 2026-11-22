namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>Where a finished transcript is kept, and enough about it to say what it was without reading it.</summary>
/// <remarks>
/// The text is not on the step (ADR013). A Terraform apply prints megabytes, once per attempt per slot, and a row that
/// carried it would make every read of the step a read of the transcript.
/// </remarks>
/// <param name="Reference">
/// Opaque to everything but the store that wrote it. It names the store as well as the object, so a transcript
/// written before an installation moved to another store stays readable after it.
/// </param>
/// <param name="Bytes">Its length in UTF-8, which is what a reader asks for a range of.</param>
/// <param name="Lines">How many lines it runs to, counting a last line with no newline after it.</param>
/// <param name="Digest">
/// <c>sha256:</c> and the hex of its SHA-256 over the UTF-8 text. It shows that the object read back is the one that
/// was written.
/// </param>
public sealed record TranscriptSeal(string Reference, long Bytes, long Lines, string Digest);

/// <summary>
/// The beginning and the end of a transcript, kept on the step once the rest is gone, and how many lines were removed
/// between the two.
/// </summary>
/// <remarks>
/// A workflow page still has to say what happened after retention has removed the transcript. The first lines say what
/// ran, and the last ones say how it ended: a failure explains itself at the bottom.
/// </remarks>
public sealed record TranscriptExcerpt(string Head, string Tail, long OmittedLines = 0);
