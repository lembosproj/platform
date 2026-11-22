using Lembos.Portal.Components.Shared;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>A hub that remembers what is followed and announces nothing, for asserting what a page keeps up with.</summary>
public sealed class RecordingActivityHub : IEntityActivityHub
{
    private readonly List<(ActivityKey Key, IActivityListener Listener)> _following = [];

    /// <summary>Every key somebody follows right now.</summary>
    public IReadOnlyList<ActivityKey> Followed
    {
        get
        {
            lock (_following)
                return _following.Select(entry => entry.Key).Distinct().ToList();
        }
    }

    public IDisposable Follow(ActivityKey key, IActivityListener listener)
    {
        lock (_following)
            _following.Add((key, listener));

        return new Unfollow(this, key, listener);
    }

    /// <summary>Delivers to whoever follows the announced id.</summary>
    public void Announce(EntityActivity activity)
    {
        List<IActivityListener> listeners;

        lock (_following)
        {
            listeners = _following
                .Where(entry => entry.Key == ActivityKey.Entity(activity.Id))
                .Select(entry => entry.Listener)
                .Distinct()
                .ToList();
        }

        foreach (var listener in listeners)
            listener.OnActivity(activity);
    }

    /// <summary>Delivers to whoever follows the announced type, as the type's own topic does.</summary>
    public void AnnounceToType(EntityActivity activity)
    {
        List<IActivityListener> listeners;

        lock (_following)
        {
            listeners = _following
                .Where(entry => entry.Key == ActivityKey.Type(activity.Type))
                .Select(entry => entry.Listener)
                .Distinct()
                .ToList();
        }

        foreach (var listener in listeners)
            listener.OnActivity(activity);
    }

    private sealed class Unfollow(RecordingActivityHub hub, ActivityKey key, IActivityListener listener) : IDisposable
    {
        public void Dispose()
        {
            lock (hub._following)
                hub._following.Remove((key, listener));
        }
    }
}
