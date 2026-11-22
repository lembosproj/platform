using Lembos.Portal.Components.Shared;
using Microsoft.Extensions.Logging;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// How a component keeps up with what it shows.
/// </summary>
/// <remarks>
/// Every page has one of these through <c>LembosComponentBase</c>, so what it gets right it gets right
/// everywhere: a burst is read once, a version already shown is not read, nothing is lost while a read is in
/// flight, and leaving the page lets go of every key.
/// </remarks>
[TestClass]
public class ActivityWatcherTests
{
    private static readonly Guid Subject = Guid.CreateVersion7();

    private static EntityActivity Change(Guid? id = null, long version = 2) =>
        new(id ?? Subject, "component", "changed", version, DateTimeOffset.UtcNow);

    // Why: a rollout announces itself several times a second while its tool is printing. One read per
    // announcement would be a request per line for one change on screen.
    [TestMethod]
    public async Task ABurstOfAnnouncements_IsReadOnce()
    {
        var page = new Page();
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);

        page.Hub.Announce(Change(), Change(version: 3), Change(version: 4));
        await page.Settled();

        Assert.AreEqual(1, page.Reads);
        Assert.AreEqual(1, page.Renders);
    }

    // Why: the page's own save reloads it, and the announcement of that save arrives while it is reloading.
    // Once the reload has shown the announced version there is nothing to read, and a duplicate delivery
    // of the same announcement costs nothing either.
    [TestMethod]
    public async Task AVersionAlreadyShown_IsNotRead()
    {
        var page = new Page();
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);
        page.Watcher.Shows(Subject, 2);

        page.Hub.Announce(Change(version: 2), Change(version: 1));
        await page.Settled();

        Assert.AreEqual(0, page.Reads);
    }

    // Why: the version is checked again once the burst has settled, not only when the announcement arrived —
    // the reload after a save lands inside the settle window.
    [TestMethod]
    public async Task AVersionShownBeforeTheBurstSettles_IsNotRead()
    {
        var page = new Page();
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);

        page.Hub.Announce(Change(version: 2));
        page.Watcher.Shows(Subject, 2);
        await page.Settled();

        Assert.AreEqual(0, page.Reads);
    }

    // Why: a newer version than the one shown is exactly the case the page exists to catch.
    [TestMethod]
    public async Task ANewerVersion_IsRead()
    {
        var page = new Page();
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);
        page.Watcher.Shows(Subject, 2);

        page.Hub.Announce(Change(version: 3));
        await page.Settled();

        Assert.AreEqual(1, page.Reads);
    }

    // Why: a page following its id hears about what is beneath it under other ids, whose versions it does not
    // track — those are always read.
    [TestMethod]
    public async Task AnAnnouncementAboutSomethingBeneath_IsRead()
    {
        var page = new Page();
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);
        page.Watcher.Shows(Subject, 9);

        page.Hub.Announce(Change(id: Guid.CreateVersion7(), version: 1));
        await page.Settled();

        Assert.AreEqual(1, page.Reads);
    }

    // Why: the flag is cleared before the read, so a change landing while a read is in flight queues another
    // rather than being folded into a read that may already have missed it.
    [TestMethod]
    public async Task AChangeDuringARead_IsReadAgain()
    {
        var page = new Page();
        var inRead = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        page.OnRead = async reads =>
        {
            if (reads == 1)
            {
                inRead.SetResult();
                await release.Task;
            }
        };
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);

        page.Hub.Announce(Change(version: 2));
        await inRead.Task;
        page.Hub.Announce(Change(version: 3));
        release.SetResult();
        await page.Settled();

        Assert.AreEqual(2, page.Reads);
    }

    // Why: a stream that dropped and came back may have missed anything, so the page reads once — once, however
    // many keys it follows on the stream that came back.
    [TestMethod]
    public async Task AStreamComingBack_ReadsOnce()
    {
        var page = new Page();
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);
        page.Watcher.Shows(Subject, 9);

        page.Hub.Resync(ActivityKey.Entity(Subject));
        page.Hub.Resync(ActivityKey.Entity(Subject));
        await page.Settled();

        Assert.AreEqual(1, page.Reads);
    }

    // Why: a list's rows change on every page of results, and the ones scrolled away must not keep delivering —
    // while the subject the page is about stays followed through it all.
    [TestMethod]
    public void FollowingAGroupAgain_LetsGoOfWhatItNoLongerShows_AndLeavesOtherGroupsAlone()
    {
        var page = new Page();
        var kept = Guid.CreateVersion7();
        var gone = Guid.CreateVersion7();
        var arrived = Guid.CreateVersion7();
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);
        page.Watcher.Follow("rows", [ActivityKey.Entity(kept), ActivityKey.Entity(gone)]);

        page.Watcher.Follow("rows", [ActivityKey.Entity(kept), ActivityKey.Entity(arrived)]);

        Assert.AreSequenceEqual(
            [ActivityKey.Entity(Subject), ActivityKey.Entity(kept), ActivityKey.Entity(arrived)],
            page.Hub.Followed, SequenceOrder.InAnyOrder);
    }

    // Why: a page that has gone must not keep the pod's streams open on its behalf.
    [TestMethod]
    public void DisposingThePage_LetsGoOfEveryKey()
    {
        var page = new Page();
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);
        page.Watcher.Follow("type", [ActivityKey.Type("component")]);

        page.Watcher.Dispose();

        Assert.IsEmpty(page.Hub.Followed);
    }

    // Why: one failed re-read leaves what is on screen, a moment stale rather than wrong, and the next
    // announcement tries again rather than finding the watcher stuck on the failure.
    [TestMethod]
    public async Task AFailedRead_IsLogged_AndTheNextAnnouncementReadsAgain()
    {
        var page = new Page();
        page.OnRead = reads => reads == 1 ? throw new HttpRequestException("The Orchestrator is away.") : Task.CompletedTask;
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);

        page.Hub.Announce(Change(version: 2));
        await page.Settled();
        page.Hub.Announce(Change(version: 3));
        await page.Settled();

        Assert.AreEqual(2, page.Reads);
        Assert.AreEqual(1, page.Log.Warnings);
    }

    // Why: the page's own token is what ends the watch, so an announcement after the reader has left must
    // not read into a component nobody is looking at.
    [TestMethod]
    public async Task AnAnnouncementAfterThePageLeft_ReadsNothing()
    {
        var page = new Page();
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);

        await page.Leaving.CancelAsync();
        page.Hub.Announce(Change(version: 2));
        await page.Settled();

        Assert.AreEqual(0, page.Reads);
        Assert.AreEqual(0, page.Log.Warnings);
    }

    private static readonly AsyncLocal<string?> Circuit = new();

    // Why: announcements arrive on the pod's shared loop, and a re-read made from there sent whatever session flowed
    // in with it — one person's page re-read as somebody else, with their token.
    [TestMethod]
    public async Task AReRead_RunsAsTheCircuitThatMadeTheWatcher_NotAsTheOneThatAnnounced()
    {
        string? readAs = null;
        Circuit.Value = "grace";
        var page = new Page { OnRead = _ => { readAs = Circuit.Value; return Task.CompletedTask; } };
        page.Watcher.Follow("subject", [ActivityKey.Entity(Subject)]);
        Circuit.Value = null;

        await Task.Run(() =>
        {
            Circuit.Value = "somebody-else";
            page.Hub.Announce(Change(version: 2));
        });
        await page.Settled();

        Assert.AreEqual("grace", readAs);
    }

    /// <summary>The page's side: its hub, its dispatcher, its reads, its renders and its log.</summary>
    private sealed class Page
    {
        private readonly List<Task> _dispatched = [];

        public RecordingHub Hub { get; } = new();

        public CountingLogger Log { get; } = new();

        public CancellationTokenSource Leaving { get; } = new();

        public int Reads { get; private set; }

        public int Renders { get; private set; }

        /// <summary>What a read does, given which read this is — for a read that waits or fails.</summary>
        public Func<int, Task> OnRead { get; set; } = _ => Task.CompletedTask;

        public ActivityWatcher Watcher => field ??= new ActivityWatcher(
            Hub, Log, Dispatch, () => Renders++, () => OnRead(++Reads), Leaving.Token)
        {
            Settle = TimeSpan.FromMilliseconds(50)
        };

        /// <summary>Every re-read the watcher has dispatched so far, finished — and a little longer, for one it has not.</summary>
        public async Task Settled()
        {
            await Task.Delay(120);

            while (_dispatched.Any(task => !task.IsCompleted))
                await Task.WhenAll(_dispatched.ToArray());
        }

        private Task Dispatch(Func<Task> work)
        {
            var task = work();
            lock (_dispatched)
                _dispatched.Add(task);
            return task;
        }
    }

    /// <summary>A hub that records who follows what, and lets a test announce.</summary>
    private sealed class RecordingHub : IEntityActivityHub
    {
        private readonly List<(ActivityKey Key, IActivityListener Listener)> _following = [];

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

        public void Announce(params EntityActivity[] activities)
        {
            foreach (var activity in activities)
            {
                foreach (var listener in Listeners(ActivityKey.Entity(activity.Id)).Concat(ListenersBeneath(activity)))
                    listener.OnActivity(activity);
            }
        }

        public void Resync(ActivityKey key)
        {
            foreach (var listener in Listeners(key))
                listener.OnResync();
        }

        /// <summary>A change under some other id reaches whoever follows the subject, as the server's fan-out would.</summary>
        private IEnumerable<IActivityListener> ListenersBeneath(EntityActivity activity) =>
            activity.Id == Subject ? [] : Listeners(ActivityKey.Entity(Subject));

        private IReadOnlyList<IActivityListener> Listeners(ActivityKey key)
        {
            lock (_following)
                return _following.Where(entry => entry.Key == key).Select(entry => entry.Listener).Distinct().ToList();
        }

        private sealed class Unfollow(RecordingHub hub, ActivityKey key, IActivityListener listener) : IDisposable
        {
            public void Dispose()
            {
                lock (hub._following)
                    hub._following.Remove((key, listener));
            }
        }
    }

    private sealed class CountingLogger : ILogger
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warnings++;
        }
    }
}
