using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;

namespace Lembos.Portal.Components.Shared;

/// <summary>Somebody following a key through the <see cref="IEntityActivityHub"/>.</summary>
public interface IActivityListener
{
    /// <summary>Something under the key changed. Called off the renderer's thread.</summary>
    void OnActivity(EntityActivity activity);

    /// <summary>
    /// The upstream stream dropped and has reconnected. Nothing that happened in between was announced, so a listener
    /// re-reads once. Called off the renderer's thread.
    /// </summary>
    void OnResync();
}

/// <summary>
/// Where a page registers what it shows, so the pod follows it.
/// </summary>
/// <remarks>
/// <b>One stream per key per pod, not one per circuit for each thing on screen.</b> A subscription opened as the
/// signed-in person is a request held open for the page's life. With every page following what it shows, that would
/// be one to three requests per circuit. The hub counts listeners per key. It opens one upstream stream, as the
/// Portal's own watcher, when the first page registers a key, and closes it when the last page leaves. So a pod only
/// receives announcements for keys that somebody on it is showing. Who may hear about a type is decided before
/// registration, from the circuit's own permission claims (see <c>LembosComponentBase.FollowTypeAsync</c>), so
/// delivery here is a lookup.
/// </remarks>
public interface IEntityActivityHub
{
    /// <summary>
    /// Starts delivering <paramref name="key"/>'s announcements to <paramref name="listener"/>, until the result is
    /// disposed.
    /// </summary>
    IDisposable Follow(ActivityKey key, IActivityListener listener);
}

/// <inheritdoc cref="IEntityActivityHub"/>
/// <remarks>
/// <b>A stream that drops comes back.</b> A watcher that logs and stops when its stream fails leaves the page out of
/// date for as long as the page stays open. Here the stream is reopened after a delay that doubles up to a ceiling.
/// Once the server has accepted it again, every listener on the key is told to re-read once, because that interval is
/// the one window in which an announcement can have been missed. A stream that lived longer than the ceiling was a
/// good connection, so its failure starts the backoff again instead of continuing it.
/// </remarks>
[UnsupportedOSPlatform("browser")]
public sealed class EntityActivityHub(
    IEntityActivityStream stream,
    ILogger<EntityActivityHub> logger) : IEntityActivityHub, IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<ActivityKey, Watch> _watches = [];
    private bool _disposed;

    /// <summary>The first wait after a stream ends. Doubled per failure up to <see cref="MaximumBackoff"/>.</summary>
    public TimeSpan InitialBackoff { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaximumBackoff { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How many keys this pod is following, which is also the number of connections it holds.</summary>
    public int Following
    {
        get
        {
            lock (_lock)
                return _watches.Count;
        }
    }

    public IDisposable Follow(ActivityKey key, IActivityListener listener)
    {
        Watch watch;
        var opened = false;

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_watches.TryGetValue(key, out watch!))
            {
                watch = new Watch(key);
                _watches[key] = watch;
                opened = true;
            }

            watch.Listeners.Add(listener);
        }

        // Started outside the lock: the loop's first act is to open a request. And started with none of the caller's
        // ambient state: the loop is the pod's, shared by every circuit following the key, and anything flowing in
        // from the circuit that happened to open it — its services, and through them its person's session — rode
        // along to every other circuit's re-read, so one person's page re-read as somebody else.
        if (opened)
        {
            using (ExecutionContext.SuppressFlow())
                watch.Reading = Task.Run(() => ReadAsync(watch));
        }

        return new Unfollowing(this, watch, listener);
    }

    private void Unfollow(Watch watch, IActivityListener listener)
    {
        lock (_lock)
        {
            if (!watch.Listeners.Remove(listener) || watch.Listeners.Count > 0)
                return;

            _watches.Remove(watch.Key);
        }

        // The last listener left: the upstream request is let go, so an idle pod holds nothing open.
        watch.Cancellation.Cancel();
    }

    private async Task ReadAsync(Watch watch)
    {
        var ct = watch.Cancellation.Token;
        var attempt = 0;
        var reconnecting = false;

        while (!ct.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            var resync = reconnecting;

            try
            {
                await foreach (var activity in stream.WatchAsync(
                                   watch.Key,
                                   () =>
                                   {
                                       // Only once the server has accepted the new subscription, so nothing
                                       // committed between the re-read and the reconnection is missed.
                                       if (resync)
                                           Tell(watch, listener => listener.OnResync());
                                   },
                                   ct))
                {
                    Tell(watch, listener => listener.OnActivity(activity));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception failure)
            {
                logger.LogWarning(failure, "The activity stream for {Key} failed.", watch.Key);
            }

            if (ct.IsCancellationRequested)
                return;

            if (Stopwatch.GetElapsedTime(started) >= MaximumBackoff)
                attempt = 0;

            var delay = TimeSpan.FromMilliseconds(Math.Min(
                InitialBackoff.TotalMilliseconds * Math.Pow(2, attempt),
                MaximumBackoff.TotalMilliseconds));
            attempt++;

            logger.LogInformation(
                "The activity stream for {Key} ended; reconnecting in {Delay}.", watch.Key, delay);

            try
            {
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            reconnecting = true;
        }
    }

    /// <summary>
    /// Delivers to every listener that the key has at this moment.
    /// </summary>
    /// <remarks>
    /// A listener that throws loses only its own announcement. The other listeners still get theirs, and the stream
    /// keeps running. The listeners are pages, and when one page fails to react, that is that page's problem.
    /// </remarks>
    private void Tell(Watch watch, Action<IActivityListener> tell)
    {
        IActivityListener[] listeners;

        lock (_lock)
            listeners = [.. watch.Listeners];

        foreach (var listener in listeners)
        {
            try
            {
                tell(listener);
            }
            catch (Exception failure)
            {
                logger.LogWarning(failure, "A listener on {Key} failed to take an announcement.", watch.Key);
            }
        }
    }

    public void Dispose()
    {
        List<Watch> watches;

        lock (_lock)
        {
            if (_disposed)
                return;

            _disposed = true;
            watches = [.. _watches.Values];
            _watches.Clear();
        }

        foreach (var watch in watches)
            watch.Cancellation.Cancel();
    }

    private sealed class Watch(ActivityKey key)
    {
        public ActivityKey Key { get; } = key;

        public List<IActivityListener> Listeners { get; } = [];

        public CancellationTokenSource Cancellation { get; } = new();

        public Task? Reading { get; set; }
    }

    private sealed class Unfollowing(EntityActivityHub hub, Watch watch, IActivityListener listener) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                hub.Unfollow(watch, listener);
        }
    }
}
