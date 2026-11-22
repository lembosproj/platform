using Lembos.Platform.Worker.Hosting.Sweeps;
using Lembos.Platform.Worker.Workflows.Retention;
using Lembos.Platform.Worker.Workflows.Retention.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lembos.Platform.Worker.Tests.Hosting.Sweeps;

/// <summary>
/// The transcript and audit sweeps' shared run (ADR003, ADR013): when a pass stops, how far one run goes, and that a
/// platform keeping everything schedules nothing.
/// </summary>
[TestClass]
public class RetentionSweepTests
{
    /// <summary>A trail of <paramref name="due"/> items, listed and removed a page at a time, counting the calls.</summary>
    private sealed class Backlog(int due, Func<IReadOnlyList<int>, int>? removes = null)
    {
        private int _left = due;

        public int Asked { get; private set; }

        public Task<IReadOnlyList<int>> ListAsync(int take)
        {
            Asked++;
            return Task.FromResult<IReadOnlyList<int>>([.. Enumerable.Range(0, Math.Min(take, _left))]);
        }

        public Task<int> RemoveAsync(IReadOnlyList<int> page)
        {
            var gone = removes?.Invoke(page) ?? page.Count;
            _left -= gone;
            return Task.FromResult(gone);
        }
    }

    // Why: a short page is the last one. Asking again after it would be one more query every run for nothing.
    [TestMethod]
    public async Task APass_StopsAtTheFirstShortPage()
    {
        var backlog = new Backlog(due: 450);

        var removed = await SweepPass.RunAsync(200, maxPages: 50, backlog.ListAsync, backlog.RemoveAsync);

        Assert.AreEqual(450, removed);
        Assert.AreEqual(3, backlog.Asked);
    }

    // Why: a year's backlog must not become one run that deletes for an hour — for the audit log, one long delete
    // holding the table. Bounded, the rest waits for the next run of the schedule.
    [TestMethod]
    public async Task APass_IsBoundedByItsPages_AndLeavesTheRestForTheNextRun()
    {
        var backlog = new Backlog(due: 100_000);

        var removed = await SweepPass.RunAsync(200, maxPages: 50, backlog.ListAsync, backlog.RemoveAsync);

        Assert.AreEqual(10_000, removed);
        Assert.AreEqual(50, backlog.Asked);
    }

    // Why: a page where nothing went — every removal refused — would come back the same next time. Asking again in
    // the same run only spins.
    [TestMethod]
    public async Task APass_StopsWhenAPageRemovesNothing()
    {
        var backlog = new Backlog(due: 1_000, removes: _ => 0);

        var removed = await SweepPass.RunAsync(200, maxPages: 50, backlog.ListAsync, backlog.RemoveAsync);

        Assert.AreEqual(0, removed);
        Assert.AreEqual(1, backlog.Asked);
    }

    // Why: zero keeps everything, and is what a worker started without the platform contract gets. It must schedule
    // nothing — not a sweep that runs hourly to find nothing.
    [TestMethod]
    public void WithRetentionAtZero_NoSweepIsEnabled_AndANegativeAgeIsRefused()
    {
        Assert.IsFalse(new AuditRetentionConfig().IsEnabled);
        Assert.IsFalse(new TranscriptRetentionConfig().IsEnabled);
        Assert.IsTrue(new AuditRetentionConfig { Retention = TimeSpan.FromDays(365) }.IsEnabled);

        var problems = new AuditRetentionConfig { Retention = TimeSpan.FromDays(-1) }.Validate().ToList();
        Assert.HasCount(1, problems);
        Assert.StartsWith("Audit:Retention", problems[0]);
    }

    // Why: the scheduler is where "off" becomes "nothing registered". Handed no Temporal client at all, it must still
    // start, because with retention off it never reaches for one.
    [TestMethod]
    public async Task TheScheduler_WithRetentionOff_RegistersNothing()
    {
        var sweep = AuditRetentionWorkflow.Sweep(new AuditRetentionConfig());
        var scheduler = new SweepScheduler(null!, sweep, "execution", NullLogger<SweepScheduler>.Instance);

        await scheduler.StartAsync(CancellationToken.None);

        Assert.AreEqual("audit-retention", sweep.ScheduleId);
    }
}
