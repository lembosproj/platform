using System.Threading.Channels;
using Lembos.Portal.Components.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// A running run's output for every page showing it, from one stream per run per pod (ADR009).
/// </summary>
[TestClass]
public class ExecutionLogHubTests
{
    public TestContext TestContext { get; set; } = null!;

    private static readonly Guid RunId = Guid.CreateVersion7();

    private static ExecutionLogChunk Chunk(int sequence, bool isFinal = false) =>
        new(Guid.Empty, 1, sequence, $"line {sequence}", isFinal);

    private static ExecutionLogHub Hub(Upstream upstream) =>
        new(upstream, NullLogger<ExecutionLogHub>.Instance)
        {
            InitialBackoff = TimeSpan.FromMilliseconds(10),
            MaximumBackoff = TimeSpan.FromMilliseconds(40)
        };

    // Why: twenty people watching one apply are twenty pages and one request held open, not twenty — the one thing
    // a stream per page could not offer once only the watcher may subscribe.
    [TestMethod]
    public async Task TwoPagesOnOneRun_ShareOneStream_AndBothReadEveryChunk()
    {
        // Given
        var upstream = new Upstream();
        using var hub = Hub(upstream);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

        var firstOpenings = new Openings();
        var secondOpenings = new Openings();

        // Both pages on the stream before anything is written: one that joins later reads from where it joined.
        var first = Read(hub, cancel.Token, count: 2, opened: firstOpenings.Tell);
        var second = Read(hub, cancel.Token, count: 2, opened: secondOpenings.Tell);
        await upstream.Opened();
        await firstOpenings.Next();
        await secondOpenings.Next();

        // When
        upstream.Write(Chunk(1));
        upstream.Write(Chunk(2));

        // Then
        Assert.AreSequenceEqual([1, 2], (await Within(first)).Select(chunk => chunk.Sequence).ToList());
        Assert.AreSequenceEqual([1, 2], (await Within(second)).Select(chunk => chunk.Sequence).ToList());
        Assert.AreEqual(1, upstream.Opens);
    }

    // Why: a page reads the store once its stream is open, so nothing falls between the two. Joining a stream that
    // is open already, it has to be told so at once, or it never reads what the run printed before it arrived.
    [TestMethod]
    public async Task APageJoiningAnOpenStream_IsToldItIsOpen()
    {
        // Given
        var upstream = new Upstream();
        using var hub = Hub(upstream);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        _ = Read(hub, cancel.Token, count: 1);
        await upstream.Opened();

        // When
        var told = new TaskCompletionSource();
        _ = Read(hub, cancel.Token, count: 1, opened: () => told.TrySetResult());

        // Then
        await told.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);
        Assert.AreEqual(1, upstream.Opens);
    }

    // Why: a pod holds open only the runs somebody on it is watching; the last page leaving lets the request go.
    [TestMethod]
    public async Task TheLastPageLeaving_ClosesTheStream()
    {
        // Given
        var upstream = new Upstream();
        using var hub = Hub(upstream);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var reading = Read(hub, cancel.Token, count: int.MaxValue);
        await upstream.Opened();

        // When
        await cancel.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => reading);

        // Then
        await upstream.Closed();
        Assert.AreEqual(0, hub.Following);
    }

    // Why: the Orchestrator ends every subscription when it stops — a rebuild, a rolling deploy — and expects the
    // client to come back. Let go, every page on the run kept a live view that never moved again until reloaded; told
    // it is open again, each page reads what the run printed while the stream was down.
    [TestMethod]
    public async Task AStreamThatDrops_IsReopened_AndEveryPageIsToldItIsOpenAgain()
    {
        // Given
        var upstream = new Upstream();
        using var hub = Hub(upstream);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var firstOpenings = new Openings();
        var secondOpenings = new Openings();

        var first = Read(hub, cancel.Token, count: 2, opened: firstOpenings.Tell);
        var second = Read(hub, cancel.Token, count: 2, opened: secondOpenings.Tell);
        await upstream.Opened();
        await firstOpenings.Next();
        await secondOpenings.Next();
        upstream.Write(Chunk(1));

        // When
        upstream.Drop();
        await upstream.Opened();
        upstream.Write(Chunk(2));

        // Then
        await firstOpenings.Next();
        await secondOpenings.Next();
        Assert.AreSequenceEqual([1, 2], (await Within(first)).Select(chunk => chunk.Sequence).ToList());
        Assert.AreSequenceEqual([1, 2], (await Within(second)).Select(chunk => chunk.Sequence).ToList());
        Assert.AreEqual(2, upstream.Opens);
    }

    // Why: the hub is the pod's. When the Portal stops, a page still reading through it has to see its stream end,
    // not wait on a channel nothing will write to again.
    [TestMethod]
    public async Task TheHubStopping_EndsTheStreamForEveryPage()
    {
        // Given
        var upstream = new Upstream();
        var hub = Hub(upstream);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var firstOpenings = new Openings();
        var secondOpenings = new Openings();

        var first = Read(hub, cancel.Token, count: int.MaxValue, opened: firstOpenings.Tell);
        var second = Read(hub, cancel.Token, count: int.MaxValue, opened: secondOpenings.Tell);
        await upstream.Opened();
        await firstOpenings.Next();
        await secondOpenings.Next();

        // When
        hub.Dispose();

        // Then
        await Within(first);
        await Within(second);
        Assert.AreEqual(0, hub.Following);
    }

    /// <summary>A page's read, failing rather than hanging the run when a chunk it waits for never comes.</summary>
    private Task<List<ExecutionLogChunk>> Within(Task<List<ExecutionLogChunk>> reading) =>
        reading.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken);

    private static Task<List<ExecutionLogChunk>> Read(
        ExecutionLogHub hub, CancellationToken ct, int count, Action? opened = null) =>
        Task.Run(async () =>
        {
            var chunks = new List<ExecutionLogChunk>();

            await foreach (var chunk in hub.WatchAsync(RunId, ct, opened))
            {
                chunks.Add(chunk);

                if (chunks.Count == count)
                    break;
            }

            return chunks;
        }, ct);

    /// <summary>The one stream per run, as the hub's tests drive it: a connection per opening.</summary>
    private sealed class Upstream : IExecutionLogStream
    {
        private readonly Channel<Channel<ExecutionLogChunk>> _openings = Channel.CreateUnbounded<Channel<ExecutionLogChunk>>();
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Channel<ExecutionLogChunk>? _current;
        private int _opens;

        public int Opens => Volatile.Read(ref _opens);

        public async IAsyncEnumerable<ExecutionLogChunk> WatchAsync(
            Guid runId,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
            Action? opened = null)
        {
            var connection = Channel.CreateUnbounded<ExecutionLogChunk>();
            Volatile.Write(ref _current, connection);
            Interlocked.Increment(ref _opens);
            opened?.Invoke();
            _openings.Writer.TryWrite(connection);

            try
            {
                await foreach (var chunk in connection.Reader.ReadAllAsync(ct))
                    yield return chunk;
            }
            finally
            {
                _closed.TrySetResult();
            }
        }

        public void Write(ExecutionLogChunk chunk) => Volatile.Read(ref _current)!.Writer.TryWrite(chunk);

        /// <summary>Ends the open connection as a dropped one ends: no error, just no more.</summary>
        public void Drop() => Volatile.Read(ref _current)!.Writer.TryComplete();

        /// <summary>Waits for the next opening.</summary>
        public Task Opened() => _openings.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        public Task Closed() => _closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>One page's being told the stream is open, to wait on one telling at a time.</summary>
    private sealed class Openings
    {
        private readonly Channel<bool> _told = Channel.CreateUnbounded<bool>();

        public void Tell() => _told.Writer.TryWrite(true);

        public Task Next() => _told.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }
}
