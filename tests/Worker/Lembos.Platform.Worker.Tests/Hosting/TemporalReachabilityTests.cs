using Lembos.ServiceDefaults.Temporal;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Hosting;

/// <summary>
/// The Worker's start waits for Temporal: a Temporal still starting holds the host back rather than ending it.
/// </summary>
[TestClass]
public sealed class TemporalReachabilityTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <summary>A check that is refused the given number of times, then answers.</summary>
    private static Func<CancellationToken, Task> AnswersAfter(int refusals, List<int> attempts) => _ =>
    {
        attempts.Add(attempts.Count + 1);
        return attempts.Count <= refusals
            ? throw new InvalidOperationException("Connection failed: Connection refused")
            : Task.CompletedTask;
    };

    private static TemporalReachability Waiting(
        Func<CancellationToken, Task> check, TimeSpan patience, List<TimeSpan> waits) =>
        new(check, "lembos-temporal:7233", NullLogger<TemporalReachability>.Instance, patience,
            (wait, _) =>
            {
                waits.Add(wait);
                return Task.CompletedTask;
            });

    // Why: a fresh install, or a Temporal restart, has the Worker up before Temporal. Its queues' workers and its
    // schedules then failed on a refused connection, the host stopped, and the pod restarted until Temporal was up,
    // leaving critical entries in the logs each time.
    [TestMethod]
    public async Task ATemporalStillStarting_IsWaitedFor_AndTheHostThenStarts()
    {
        // Given
        var attempts = new List<int>();
        var waits = new List<TimeSpan>();
        var reachability = Waiting(AnswersAfter(refusals: 3, attempts), TemporalReachability.Patience, waits);

        // When
        await reachability.StartingAsync(TestContext.CancellationToken);

        // Then
        Assert.HasCount(4, attempts);
        Assert.AreSequenceEqual([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)], waits);
    }

    // Why: a Temporal that never answers, or refuses the Worker's certificate, must still end the host, so the pod
    // restarts and says why, rather than a Worker that waits for ever and serves no queue.
    [TestMethod]
    public async Task ATemporalThatNeverAnswers_EndsTheHost_OnceThePatienceIsSpent()
    {
        // Given
        var attempts = new List<int>();
        var reachability = Waiting(AnswersAfter(refusals: int.MaxValue, attempts), TimeSpan.FromSeconds(5), []);

        // When
        var refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            reachability.StartingAsync(TestContext.CancellationToken));

        // Then
        Assert.Contains("Connection refused", refused.Message);
        Assert.HasCount(4, attempts);
    }
}
