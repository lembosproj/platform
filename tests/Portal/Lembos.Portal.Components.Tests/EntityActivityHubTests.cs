using System.Threading.Channels;
using Lembos.Portal.Components.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Portal.Components.Tests;

/// <summary>
/// One stream per key per pod, kept open while anybody follows the key and brought back when it drops.
/// </summary>
[TestClass]
public class EntityActivityHubTests
{
    private static readonly ActivityKey Key = ActivityKey.Entity(Guid.CreateVersion7());

    private static EntityActivity Change() =>
        new(Key.EntityId!.Value, "component", "changed", 2, DateTimeOffset.UtcNow);

    private static EntityActivityHub Hub(Stream stream) =>
        new(stream, NullLogger<EntityActivityHub>.Instance)
        {
            InitialBackoff = TimeSpan.FromMilliseconds(10),
            MaximumBackoff = TimeSpan.FromMilliseconds(40)
        };

    // Why: forty people with one environment open are forty circuits and one upstream request, not forty.
    [TestMethod]
    public async Task TwoListenersOnOneKey_ShareOneStream_AndBothHear()
    {
        var stream = new Stream();
        using var hub = Hub(stream);
        var first = new Listener();
        var second = new Listener();

        using var one = hub.Follow(Key, first);
        using var two = hub.Follow(Key, second);
        await stream.Opened(1);
        stream.Attempts[0].Writer.TryWrite(Change());

        await first.Heard(1);
        await second.Heard(1);
        Assert.HasCount(1, stream.Attempts);
        Assert.AreEqual(1, hub.Following);
    }

    // Why: a pod only ever holds open the keys somebody on it is showing. The last page leaving a key is what
    // lets its request go, and the next page arriving opens a new one.
    [TestMethod]
    public async Task TheLastListenerLeaving_ClosesTheStream_AndTheNextOpensANewOne()
    {
        var stream = new Stream();
        using var hub = Hub(stream);
        var listener = new Listener();

        var first = hub.Follow(Key, listener);
        var second = hub.Follow(Key, listener);
        await stream.Opened(1);
        first.Dispose();
        Assert.AreEqual(1, hub.Following);

        second.Dispose();
        await stream.Attempts[0].Closed();
        Assert.AreEqual(0, hub.Following);

        using var again = hub.Follow(Key, listener);
        await stream.Opened(2);
        Assert.AreEqual(1, hub.Following);
    }

    // Why: a watcher that logged and stopped left the page not keeping up for as long as it stayed open. A
    // stream that ends is reopened, and once the server has accepted it every listener re-reads once for
    // whatever was missed in between.
    [TestMethod]
    public async Task AStreamThatEnds_IsReopened_AndListenersResyncOnce()
    {
        var stream = new Stream();
        using var hub = Hub(stream);
        var listener = new Listener();

        using var following = hub.Follow(Key, listener);
        await stream.Opened(1);
        stream.Attempts[0].Writer.Complete();

        await stream.Opened(2);
        Assert.AreEqual(1, listener.Resyncs);
        Assert.AreEqual(1, hub.Following);
    }

    // Why: the listeners are pages, and one page's failure to react is that page's problem — not the
    // other pages' and not the stream's.
    [TestMethod]
    public async Task AListenerThatThrows_CostsNobodyElseTheAnnouncement()
    {
        var stream = new Stream();
        using var hub = Hub(stream);
        var failing = new Listener { Throws = true };
        var other = new Listener();

        using var one = hub.Follow(Key, failing);
        using var two = hub.Follow(Key, other);
        await stream.Opened(1);
        stream.Attempts[0].Writer.TryWrite(Change());
        stream.Attempts[0].Writer.TryWrite(Change());

        await other.Heard(2);
        Assert.HasCount(1, stream.Attempts);
    }

    // Why: a key is what the server fans out on; two keys are two conversations.
    [TestMethod]
    public async Task DifferentKeys_OpenDifferentStreams()
    {
        var stream = new Stream();
        using var hub = Hub(stream);
        var listener = new Listener();

        using var one = hub.Follow(Key, listener);
        using var two = hub.Follow(ActivityKey.Type("component"), listener);
        await stream.Opened(2);

        Assert.AreEqual(2, hub.Following);
    }

    private static readonly AsyncLocal<string?> Circuit = new();

    // Why: the loop is shared by every circuit on the pod. Whatever flowed in from the circuit that opened it — its
    // services, its person's session — reached every other circuit's re-read.
    [TestMethod]
    public async Task TheSharedStream_CarriesNothingOfTheCircuitThatOpenedIt()
    {
        string? seen = "unset";
        var stream = new Stream { OnWatch = () => seen = Circuit.Value };
        using var hub = Hub(stream);

        Circuit.Value = "grace";
        using var following = hub.Follow(Key, new Listener());
        Circuit.Value = null;
        await stream.Opened(1);

        Assert.IsNull(seen);
    }

    private sealed class Listener : IActivityListener
    {
        private int _heard;
        private int _resyncs;

        public bool Throws { get; init; }

        public int Resyncs => Volatile.Read(ref _resyncs);

        public void OnActivity(EntityActivity activity)
        {
            Interlocked.Increment(ref _heard);

            if (Throws)
                throw new InvalidOperationException("This page cannot take it.");
        }

        public void OnResync() => Interlocked.Increment(ref _resyncs);

        public Task Heard(int count) => Until(() => Volatile.Read(ref _heard) >= count);
    }

    /// <summary>An upstream whose every attempt is a channel the test writes to or completes.</summary>
    private sealed class Stream : IEntityActivityStream
    {
        public List<Attempt> Attempts { get; } = [];

        /// <summary>Run as each attempt opens, on the loop that opened it.</summary>
        public Action OnWatch { get; init; } = () => { };

        public IAsyncEnumerable<EntityActivity> WatchAsync(ActivityKey key, Action opened, CancellationToken ct)
        {
            OnWatch();
            var attempt = new Attempt();

            // Told first, recorded second: a test that waits for an attempt then finds every listener already told it
            // opened, rather than racing the hub to the count.
            opened();

            lock (Attempts)
                Attempts.Add(attempt);

            return attempt.ReadAsync(ct);
        }

        public Task Opened(int attempts) => Until(() =>
        {
            lock (Attempts)
                return Attempts.Count >= attempts;
        });
    }

    private sealed class Attempt
    {
        private readonly Channel<EntityActivity> _channel = Channel.CreateUnbounded<EntityActivity>();
        private readonly TaskCompletionSource _closed = new();

        public ChannelWriter<EntityActivity> Writer => _channel.Writer;

        public Task Closed() => _closed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        public async IAsyncEnumerable<EntityActivity> ReadAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            try
            {
                await foreach (var activity in _channel.Reader.ReadAllAsync(ct))
                    yield return activity;
            }
            finally
            {
                _closed.TrySetResult();
            }
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("The condition was not met in time.");

            await Task.Delay(5);
        }
    }
}
