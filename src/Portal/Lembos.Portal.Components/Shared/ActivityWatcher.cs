using Microsoft.Extensions.Logging;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Follows what one component shows, and re-reads it when something there changes.
/// </summary>
/// <remarks>
/// <b>Every page has one, through <see cref="LembosComponentBase"/>, not only the pages that ask for one.</b>
/// Without a watcher, a page shows what it has read until somebody presses refresh. ADR017's premise is that a screen
/// cannot misrepresent the server, and a stale screen does. A page says what it shows (its own id, the parents it
/// draws, the rows of its list, its type) and how to re-read it. The watcher follows those keys through the pod's hub,
/// turns a burst of announcements into one read, and stops when the page ends.
/// <para>
/// <b>A burst is read once.</b> The first announcement schedules a re-read after <see cref="Settle"/>. Announcements
/// that arrive in the meantime join that re-read. The flag is cleared before the read, not after. So a change that
/// lands while the read is running queues another read, and is not lost in a read that may have missed it.
/// </para>
/// <para>
/// <b>A re-read runs in the page's own circuit.</b> Announcements arrive on the hub's loop, which belongs to no
/// circuit, and a read made from there finds no session to send. So the watcher keeps the context it was created in,
/// inside the page's circuit, and starts every re-read from it.
/// </para>
/// <para>
/// <b>A concurrency token already shown is not re-read.</b> Each announcement carries the entity's token, and the page
/// says which token it shows after every read. After its own save, a page would read again, because the announcement
/// of the save arrives while the page is already reloading. That read is skipped once the reload has shown the token.
/// For the same reason, a duplicate delivery costs nothing.
/// </para>
/// </remarks>
/// <param name="hub">The pod's registry of followed keys.</param>
/// <param name="logger">The page's logger, so a failed re-read is reported under the page that failed.</param>
/// <param name="dispatch">
/// The page's <c>InvokeAsync</c>. Announcements arrive off the renderer's thread, and a re-read touches the
/// page's state.
/// </param>
/// <param name="render">The page's <c>StateHasChanged</c>, called after each re-read.</param>
/// <param name="refresh">How this page re-reads what it shows.</param>
/// <param name="cancellation">The page's token, which is what ends the watch.</param>
public sealed class ActivityWatcher(
    IEntityActivityHub hub,
    ILogger logger,
    Func<Func<Task>, Task> dispatch,
    Action render,
    Func<Task> refresh,
    CancellationToken cancellation) : IActivityListener, IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Dictionary<ActivityKey, IDisposable>> _groups = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, long> _shown = [];
    private readonly Dictionary<Guid, long> _announced = [];
    private readonly ExecutionContext? _circuit = ExecutionContext.Capture();
    private bool _resync;
    private bool _disposed;
    private int _queued;

    /// <summary>
    /// How long the watcher waits after the first announcement of a burst before the page re-reads once.
    /// </summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromMilliseconds(400);

    /// <summary>Every key followed, across all groups. Tests read it, and a page may read it too.</summary>
    public IReadOnlyCollection<ActivityKey> Following
    {
        get
        {
            lock (_lock)
                return _groups.Values.SelectMany(group => group.Keys).Distinct().ToList();
        }
    }

    /// <summary>
    /// Makes <paramref name="group"/> follow exactly <paramref name="keys"/>. Keys it followed that are no longer
    /// wanted are released, new keys are followed, and keys that stay are left alone.
    /// </summary>
    /// <remarks>
    /// The watcher keeps groups rather than one set, because the parts of a page change at different times: the
    /// subject when the route changes, the parents after each read, the rows after each page of a list. Replacing a
    /// group leaves the others as they were.
    /// </remarks>
    public void Follow(string group, IEnumerable<ActivityKey> keys)
    {
        var wanted = keys.ToHashSet();
        List<IDisposable> dropped = [];

        lock (_lock)
        {
            if (_disposed)
                return;

            if (!_groups.TryGetValue(group, out var followed))
            {
                followed = [];
                _groups[group] = followed;
            }

            foreach (var (key, following) in followed.Where(entry => !wanted.Contains(entry.Key)).ToList())
            {
                followed.Remove(key);
                dropped.Add(following);
            }

            foreach (var key in wanted.Where(key => !followed.ContainsKey(key)))
                followed[key] = hub.Follow(key, this);
        }

        foreach (var following in dropped)
            following.Dispose();
    }

    /// <summary>
    /// Records the concurrency token of <paramref name="id"/> that the page shows now, or that it is unknown.
    /// </summary>
    public void Shows(Guid id, long? concurrencyToken)
    {
        lock (_lock)
        {
            if (concurrencyToken is { } shown)
                _shown[id] = shown;
            else
                _shown.Remove(id);
        }
    }

    void IActivityListener.OnActivity(EntityActivity activity)
    {
        lock (_lock)
        {
            if (IsShown(activity.Id, activity.ConcurrencyToken))
                return;

            _announced[activity.Id] = Math.Max(_announced.GetValueOrDefault(activity.Id), activity.ConcurrencyToken);
        }

        Queue();
    }

    void IActivityListener.OnResync() => Resync();

    /// <summary>Re-reads once, whatever the page shows. It is for a reason that no announcement carries.</summary>
    public void Resync()
    {
        lock (_lock)
            _resync = true;

        Queue();
    }

    private bool IsShown(Guid id, long concurrencyToken) =>
        _shown.TryGetValue(id, out var shown) && shown >= concurrencyToken;

    private void Queue()
    {
        if (cancellation.IsCancellationRequested || Interlocked.Exchange(ref _queued, 1) == 1)
            return;

        if (_circuit is null)
            _ = dispatch(RefreshSettledAsync);
        else
            ExecutionContext.Run(_circuit, _ => _ = dispatch(RefreshSettledAsync), null);
    }

    private async Task RefreshSettledAsync()
    {
        try
        {
            await Task.Delay(Settle, cancellation);

            bool due;

            lock (_lock)
            {
                // Cleared under the lock, before deciding: an announcement arriving from here on queues the
                // next read rather than folding into this one.
                Interlocked.Exchange(ref _queued, 0);

                // Checked again now rather than when it arrived: the page may have shown the announced
                // token in the meantime — after its own save, typically — and then there is nothing to read.
                due = _resync || _announced.Any(entry => !IsShown(entry.Key, entry.Value));
                _announced.Clear();
                _resync = false;
            }

            if (!due)
                return;

            await refresh();
            render();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The page went away.
        }
        catch (Exception failure)
        {
            // One failed re-read leaves what is on screen, a moment stale rather than wrong; the next
            // announcement tries again.
            Interlocked.Exchange(ref _queued, 0);
            logger.LogWarning(failure, "Re-reading after activity failed.");
        }
    }

    public void Dispose()
    {
        List<IDisposable> all;

        lock (_lock)
        {
            if (_disposed)
                return;

            _disposed = true;
            all = [.. _groups.Values.SelectMany(group => group.Values)];
            _groups.Clear();
        }

        foreach (var following in all)
            following.Dispose();
    }
}
