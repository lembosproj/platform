using System.Runtime.Versioning;

namespace Lembos.Portal.Components.Shared;

/// <summary>One piece of a running delivery run's transcript, as the Portal receives it.</summary>
/// <param name="StepId">
/// Which step produced it. A run has several transcripts, and a reader who watches a step does not want the plan mixed
/// into it.
/// </param>
/// <param name="Attempt">
/// Which attempt at the step printed it. Together with <paramref name="Sequence"/>, it gives the chunk's place in the
/// step's transcript. A reader compares that place with the last chunk that the read from the store covered.
/// </param>
/// <param name="IsFinal">
/// Whether that phase has ended. It tells the page that silence means finished, not slow.
/// </param>
public sealed record ExecutionLogChunk(Guid StepId, int Attempt, int Sequence, string Text, bool IsFinal);

/// <summary>
/// Watching a delivery run as it happens.
/// </summary>
/// <remarks>
/// An interface for the same reason as <see cref="ISpecDocumentFetcher"/>. The implementation holds an HTTP response
/// open for as long as a Terraform apply takes, and a page that renders a run has to be testable without one.
/// </remarks>
[UnsupportedOSPlatform("browser")]
public interface IExecutionLogStream
{
    /// <summary>
    /// Yields the run's output until it ends or the caller stops reading.
    /// </summary>
    /// <remarks>
    /// From where the run is now, not from the beginning, because the channel is live. What the run printed before is
    /// read from the transcript store once the stream is open, so nothing is lost between the two (ADR013).
    /// </remarks>
    /// <param name="runId">The run to watch.</param>
    /// <param name="opened">
    /// Called once the server has accepted the subscription. That is when the caller should read the store.
    /// </param>
    IAsyncEnumerable<ExecutionLogChunk> WatchAsync(Guid runId, CancellationToken ct, Action? opened = null);
}
