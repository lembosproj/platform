using System.Text;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using StrawberryShake;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// Carries one step's output to whoever is watching its group, while it is still running.
/// </summary>
/// <remarks>
/// <b>Batched, not per line.</b> A plan writes hundreds of lines in bursts, and an apply writes them over minutes. A
/// call per line would make hundreds of round trips to send what one call can, and the lines would not reach a reader
/// any sooner than the reader can read them. Lines collect until there are enough of them or enough time has passed.
/// This reads as live output, without a flood of calls.
/// <para>
/// <b>What it sends is the transcript.</b> The Orchestrator publishes each chunk to whoever is watching, and keeps it
/// in the step's transcript. The transcript is sealed when the step closes (ADR013). So the relay is flushed before the
/// step is closed, and a chunk that arrives after the seal is refused. A failure to deliver a chunk is still
/// swallowed. An apply against somebody's cloud must not stop because the API restarted between two lines of output.
/// Where nothing got through, the output that the executor sends when it closes the step takes its place.
/// </para>
/// <para>
/// The relay is called from inside a long-running activity. It is not an activity itself. An activity per chunk would
/// put hundreds of entries in the workflow history for output that the history has no reason to hold, and the history
/// is replayed on every task.
/// </para>
/// </remarks>
/// <param name="id">The group's execution. A reader watches the output under it.</param>
/// <param name="attempt">
/// Which attempt at the step this is. When a worker leaves a step part way through, another worker runs it again and
/// numbers its chunks from one again. The attempt keeps the two sets of chunks apart in the store.
/// </param>
/// <param name="sequence">
/// The last number that this step's chunks used. Several phases can share one step: an approved apply plans again in
/// the step that it then applies in. Each phase has a relay of its own. So the numbering goes on from where the
/// previous relay stopped. If it started again, it would use numbers that the store already holds.
/// </param>
internal sealed class ExecutionLogRelay(
    IOrchestratorInternalClient orchestrator,
    ILogger logger,
    Guid id,
    Guid stepId,
    int attempt,
    int sequence) : IAsyncDisposable
{
    /// <summary>How many lines are worth a call on their own.</summary>
    private const int BatchLines = 40;

    /// <summary>How long a partial batch waits before going anyway, so a slow apply still looks alive.</summary>
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// How long one send may take.
    /// </summary>
    /// <remarks>
    /// A send has its own time limit and does not use the step's token. A cancelled step's token is cancelled exactly
    /// when the tool prints why it stopped. Those are the lines that the person who cancelled wants to keep, and a send
    /// tied to the token would drop them.
    /// </remarks>
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// Terraform's readers raise their events on threads of their own, so the buffer is shared state.
    /// </summary>
    private readonly Lock _gate = new();
    private readonly StringBuilder _buffer = new();

    private DateTimeOffset _lastSentAt = DateTimeOffset.UtcNow;
    private int _lines;
    private int _sequence = sequence;
    private bool _closed;

    /// <summary>The last number this relay used, which the next relay on the same step carries on from.</summary>
    public int Sequence => Volatile.Read(ref _sequence);

    /// <summary>
    /// The in-flight send, kept so the next one queues behind it.
    /// </summary>
    /// <remarks>
    /// Each send is chained to the one before, not started without waiting for it. Chunks carry a sequence, and a
    /// reader appends them in order. Two overlapping sends would gain nothing: the only difference they could make is
    /// that the second is published before the first.
    /// </remarks>
    private Task _sending = Task.CompletedTask;

    /// <summary>Takes one line, and sends what has accumulated when it is worth sending.</summary>
    public void Append(string line)
    {
        string? chunk = null;

        lock (_gate)
        {
            _buffer.AppendLine(line);
            _lines++;

            if (_lines >= BatchLines || DateTimeOffset.UtcNow - _lastSentAt >= MaxDelay)
                chunk = Take();
        }

        if (chunk is not null)
            Queue(chunk, isFinal: false);
    }

    /// <summary>
    /// Sends what is left and says the phase has ended.
    /// </summary>
    /// <remarks>
    /// The final chunk is always sent, even when it is empty. It is what turns a reader's spinner off. Silence cannot
    /// tell a phase that has finished from one that is only quiet.
    /// <para>
    /// The final chunk is sent only once. The step is closed after this, and the relay is disposed a second time on the
    /// way out.
    /// </para>
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        string? chunk = null;

        lock (_gate)
        {
            if (!_closed)
            {
                _closed = true;
                chunk = Take();
            }
        }

        if (chunk is not null)
            Queue(chunk, isFinal: true);

        await _sending;
    }

    /// <summary>Empties the buffer. Called under the lock.</summary>
    private string Take()
    {
        var text = _buffer.ToString();

        _buffer.Clear();
        _lines = 0;
        _lastSentAt = DateTimeOffset.UtcNow;

        return text;
    }

    private void Queue(string text, bool isFinal)
    {
        var sequence = Interlocked.Increment(ref _sequence);

        _sending = _sending.ContinueWith(
            async _ => await SendAsync(text, sequence, isFinal),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default).Unwrap();
    }

    private async Task SendAsync(string text, int sequence, bool isFinal)
    {
        try
        {
            using var timeout = new CancellationTokenSource(SendTimeout);

            var result = await orchestrator.AppendExecutionLog.ExecuteAsync(
                new AppendExecutionLogInput
                {
                    Id = id,
                    StepId = stepId,
                    Attempt = attempt,
                    Sequence = sequence,
                    Text = text,
                    IsFinal = isFinal
                },
                timeout.Token);

            result.EnsureNoErrors(data => data.AppendExecutionLog);
        }
        catch (Exception failure)
        {
            // Debug rather than warning: a step with nobody watching would otherwise fill the log with
            // reports that nobody was watching.
            logger.LogDebug(
                failure,
                "Could not publish output for step {StepId} of {Id}.",
                stepId, id);
        }
    }
}
