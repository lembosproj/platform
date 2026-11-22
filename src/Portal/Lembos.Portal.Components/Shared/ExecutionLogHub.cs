using System.Diagnostics;
using System.Runtime.Versioning;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Gives the output of a running run to every page on this pod that shows it, from one stream per run.
/// </summary>
/// <remarks>
/// <b>One upstream stream per run, opened as the Portal's watcher.</b> Subscriptions are in the internal schema, which
/// is served only to the platform's own machines (ADR009). So a page cannot open one as the person using it. One
/// stream per open page would also mean one long request per viewer of a Terraform apply. The first page to watch a
/// run opens the stream, and the last page to leave closes it. Every page in between reads the same chunks.
/// <para>
/// Who may see a run's output is decided where the page that shows it read the run as the person using it. A run's
/// read permission reads every run (ADR006), and the run's stored transcript holds what this hub streams. So the live
/// view shows nobody anything that the store would not.
/// </para>
/// <para>
/// <b>A stream that drops is opened again.</b> The Orchestrator's topic never ends on its own. A page learns from the
/// run that the run finished, and then leaves. So a stream that ends while pages are still on it was dropped, for
/// example by an Orchestrator restart, a rolling deploy or a lost connection. It is reopened after a delay that
/// doubles up to a maximum, as <see cref="EntityActivityHub"/> reopens its own. Once the server has accepted it
/// again, every page is told that it is open again. What the run printed in between is in the store, and only a
/// read finds it.
/// </para>
/// </remarks>
[UnsupportedOSPlatform("browser")]
public sealed class ExecutionLogHub(
    [FromKeyedServices(ExecutionLogHub.Upstream)] IExecutionLogStream upstream,
    ILogger<ExecutionLogHub> logger) : IExecutionLogStream, IDisposable
{
    /// <summary>
    /// The key the upstream stream is registered under. In the host it is <see cref="ExecutionLogStream"/>.
    /// </summary>
    public const string Upstream = "upstream";

    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, Watch> _watches = [];

    /// <summary>The first wait after a stream ends. Doubled per failure up to <see cref="MaximumBackoff"/>.</summary>
    public TimeSpan InitialBackoff { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaximumBackoff { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How many runs this pod is streaming. That is also the number of upstream connections.</summary>
    public int Following
    {
        get
        {
            lock (_lock)
                return _watches.Count;
        }
    }

    public async IAsyncEnumerable<ExecutionLogChunk> WatchAsync(
        Guid runId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
        Action? opened = null)
    {
        var reader = new Reader(opened);
        Watch watch;
        bool starting;
        bool alreadyOpen;

        lock (_lock)
        {
            starting = !_watches.TryGetValue(runId, out watch!);

            if (starting)
            {
                watch = new Watch(runId);
                _watches[runId] = watch;
            }

            watch.Readers.Add(reader);
            alreadyOpen = watch.Opened;
        }

        // Not one of the caller's: the stream is the pod's, shared by every circuit on the run, and anything flowing in
        // from the circuit that opened it would ride along to the others.
        if (starting)
        {
            using (ExecutionContext.SuppressFlow())
                watch.Reading = Task.Run(() => ReadAsync(watch));
        }

        // A page joining a stream the server accepted already: it is open for this page now too.
        if (alreadyOpen)
            opened?.Invoke();

        try
        {
            await foreach (var chunk in reader.Chunks.Reader.ReadAllAsync(ct))
                yield return chunk;
        }
        finally
        {
            Leave(watch, reader);
        }
    }

    private void Leave(Watch watch, Reader reader)
    {
        lock (_lock)
        {
            if (!watch.Readers.Remove(reader) || watch.Readers.Count > 0)
                return;

            if (_watches.TryGetValue(watch.RunId, out var current) && current == watch)
                _watches.Remove(watch.RunId);
        }

        // The last page left: the upstream request is let go, so a pod nobody is watching holds nothing open.
        watch.Cancellation.Cancel();
    }

    private async Task ReadAsync(Watch watch)
    {
        var ct = watch.Cancellation.Token;
        var attempt = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                var started = Stopwatch.GetTimestamp();

                try
                {
                    await foreach (var chunk in upstream.WatchAsync(watch.RunId, ct, () => Opened(watch)))
                    {
                        foreach (var reader in ReadersOf(watch))
                            reader.Chunks.Writer.TryWrite(chunk);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception failure)
                {
                    logger.LogWarning(failure, "The live view of run {RunId} failed.", watch.RunId);
                }

                // Closed until the server accepts again, so a page joining in between waits for that, as the first did.
                lock (_lock)
                    watch.Opened = false;

                if (ct.IsCancellationRequested)
                    return;

                if (Stopwatch.GetElapsedTime(started) >= MaximumBackoff)
                    attempt = 0;

                var delay = TimeSpan.FromMilliseconds(Math.Min(
                    InitialBackoff.TotalMilliseconds * Math.Pow(2, attempt),
                    MaximumBackoff.TotalMilliseconds));
                attempt++;

                logger.LogInformation(
                    "The live view of run {RunId} ended; reconnecting in {Delay}.", watch.RunId, delay);

                try
                {
                    await Task.Delay(delay, ct);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
        finally
        {
            Reader[] remaining;

            lock (_lock)
            {
                if (_watches.TryGetValue(watch.RunId, out var current) && current == watch)
                    _watches.Remove(watch.RunId);

                remaining = [.. watch.Readers];
            }

            // Pages are still on it only when the hub itself is stopping: theirs ends with it.
            foreach (var reader in remaining)
                reader.Chunks.Writer.TryComplete();
        }
    }

    private void Opened(Watch watch)
    {
        Reader[] readers;

        lock (_lock)
        {
            watch.Opened = true;
            readers = [.. watch.Readers];
        }

        foreach (var reader in readers)
        {
            try
            {
                reader.Opened?.Invoke();
            }
            catch (Exception failure)
            {
                // One page failing to react costs that page its read, not the others theirs.
                logger.LogWarning(failure, "A page watching run {RunId} failed to take the stream's opening.", watch.RunId);
            }
        }
    }

    private Reader[] ReadersOf(Watch watch)
    {
        lock (_lock)
            return [.. watch.Readers];
    }

    public void Dispose()
    {
        Watch[] watches;

        lock (_lock)
        {
            watches = [.. _watches.Values];
            _watches.Clear();
        }

        foreach (var watch in watches)
            watch.Cancellation.Cancel();
    }

    private sealed class Watch(Guid runId)
    {
        public Guid RunId { get; } = runId;
        public List<Reader> Readers { get; } = [];
        public CancellationTokenSource Cancellation { get; } = new();
        public bool Opened { get; set; }
        public Task? Reading { get; set; }
    }

    /// <summary>
    /// One page's place on the stream: what it has yet to read, and what to tell it when the stream opens.
    /// </summary>
    private sealed class Reader(Action? opened)
    {
        public Action? Opened { get; } = opened;

        public Channel<ExecutionLogChunk> Chunks { get; } =
            Channel.CreateUnbounded<ExecutionLogChunk>(new UnboundedChannelOptions { SingleReader = true });
    }
}
