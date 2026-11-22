using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Lembos.WorkflowTriggers.Tests;

/// <summary>A context that holds the trigger table and nothing else.</summary>
internal sealed class TriggerTestContext(DbContextOptions<TriggerTestContext> options)
    : DbContext(options), IWorkflowTriggerContext
{
    public DbSet<WorkflowTrigger> WorkflowTriggers => Set<WorkflowTrigger>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddWorkflowTriggers();
}

[TestClass]
public class EfWorkflowTriggerStoreTests
{
    private SqliteConnection _connection = null!;
    private DbContextOptions<TriggerTestContext> _options = null!;
    private FakeTimeProvider _clock = null!;

    [TestInitialize]
    public void Setup()
    {
        // A shared in-memory database rather than a file, kept alive by holding the connection open.
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<TriggerTestContext>().UseSqlite(_connection).Options;
        _clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-08-24T09:00:00Z"));

        using var context = new TriggerTestContext(_options);
        context.Database.EnsureCreated();
    }

    [TestCleanup]
    public void Teardown() => _connection.Dispose();

    // Why: the claim has to lease and return in one statement. Read-then-update would let two dispatchers
    // both see the same row as claimable, and the attempt counter — which is what makes a stuck trigger
    // visible — would undercount every duplicate.
    [TestMethod]
    public async Task Claim_LeasesTheRowAndCountsTheAttempt()
    {
        // Given
        var trigger = NewTrigger();
        await SeedAsync(trigger);

        // When
        var claimed = await ClaimAsync(batchSize: 10, lease: TimeSpan.FromMinutes(1));

        // Then
        Assert.AreEqual(trigger.Id, claimed.Single().Id);
        Assert.AreEqual(1, claimed.Single().Attempts);

        var stored = await ReadAsync(trigger.Id);
        Assert.AreEqual(_clock.GetUtcNow() + TimeSpan.FromMinutes(1), stored!.LeasedUntil);
    }

    // Why: a leased trigger is in flight. Claiming it again is a second dispatcher racing the first, which
    // is exactly what the lease exists to prevent.
    [TestMethod]
    public async Task Claim_SkipsATriggerWhoseLeaseHasNotExpired()
    {
        // Given
        await SeedAsync(NewTrigger());
        await ClaimAsync(batchSize: 10, lease: TimeSpan.FromMinutes(1));

        // When — half a minute later, still leased
        _clock.Advance(TimeSpan.FromSeconds(30));
        var second = await ClaimAsync(batchSize: 10, lease: TimeSpan.FromMinutes(1));

        // Then
        Assert.IsEmpty(second);
    }

    // Why: the lease expiring *is* the retry. A dispatcher that died holding a claim must not take the
    // trigger with it.
    [TestMethod]
    public async Task Claim_ReclaimsATriggerWhoseLeaseExpired()
    {
        // Given
        var trigger = NewTrigger();
        await SeedAsync(trigger);
        await ClaimAsync(batchSize: 10, lease: TimeSpan.FromMinutes(1));

        // When
        _clock.Advance(TimeSpan.FromMinutes(2));
        var second = await ClaimAsync(batchSize: 10, lease: TimeSpan.FromMinutes(1));

        // Then
        Assert.AreEqual(trigger.Id, second.Single().Id);
        Assert.AreEqual(2, second.Single().Attempts, "the reclaim is a second attempt and is counted as one");
    }

    // Why: this is the ordering guarantee. Two changes to one user must reach Identity in the order they were
    // made, and the only thing enforcing that is the claim refusing to hand out a partition's second row
    // while its first is still owed.
    [TestMethod]
    public async Task Claim_TakesOnlyTheOldestTriggerPerPartition()
    {
        // Given — two for one user, one for another
        var (older, newer) = OrderedPair("user-1");
        var other = NewTrigger("user-2");
        await SeedAsync(older, newer, other);

        // When
        var claimed = await ClaimAsync(batchSize: 10, lease: TimeSpan.FromMinutes(1));

        // Then
        Assert.AreSequenceEqual(
            [older.Id, other.Id], claimed.Select(trigger => trigger.Id).ToList(), SequenceOrder.InAnyOrder, "the newer trigger for user-1 must wait for the older one to be discharged");
    }

    // Why: the companion to the above. Once the first is gone the second becomes claimable — the partition is
    // serialized, not blocked.
    [TestMethod]
    public async Task Claim_ReleasesThePartitionOnceTheOldestTriggerIsCompleted()
    {
        // Given
        var (older, newer) = OrderedPair("user-1");
        await SeedAsync(older, newer);

        await ClaimAsync(batchSize: 10, lease: TimeSpan.FromMinutes(1));

        // When
        await using (var context = new TriggerTestContext(_options))
            await new EfWorkflowTriggerStore<TriggerTestContext>(context, _clock)
                .CompleteAsync(older.Id, TestContext.CancellationTokenSource.Token);

        var claimed = await ClaimAsync(batchSize: 10, lease: TimeSpan.FromMinutes(1));

        // Then
        Assert.AreEqual(newer.Id, claimed.Single().Id);
    }

    // Why: deferring is the only thing that happens to a failed trigger, so it must move the lease forward
    // and leave the row where it is.
    [TestMethod]
    public async Task Defer_PushesTheLeaseOutAndKeepsTheRow()
    {
        // Given
        var trigger = NewTrigger();
        await SeedAsync(trigger);

        // When
        await using (var context = new TriggerTestContext(_options))
            await new EfWorkflowTriggerStore<TriggerTestContext>(context, _clock)
                .DeferAsync(trigger.Id, TimeSpan.FromMinutes(5), "it went wrong",
                    TestContext.CancellationTokenSource.Token);

        // Then
        var stored = await ReadAsync(trigger.Id);
        Assert.IsNotNull(stored);
        Assert.AreEqual(_clock.GetUtcNow() + TimeSpan.FromMinutes(5), stored.LeasedUntil);
        Assert.AreEqual("it went wrong", stored.LastError);
    }

    // Why: the gauge an alert is built on. If it reported anything but the age of the genuinely oldest owed
    // row, a permanently stuck trigger would hide behind a stream of healthy ones.
    [TestMethod]
    public async Task Snapshot_ReportsThePendingCountAndTheOldestAge()
    {
        // Given
        await SeedAsync(NewTrigger("user-1"), NewTrigger("user-2"));
        _clock.Advance(TimeSpan.FromMinutes(3));

        // When
        await using var context = new TriggerTestContext(_options);
        var snapshot = await new EfWorkflowTriggerStore<TriggerTestContext>(context, _clock)
            .SnapshotAsync(TestContext.CancellationTokenSource.Token);

        // Then
        Assert.AreEqual(2, snapshot.Pending);
        Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMinutes(3), snapshot.OldestPendingAge);
    }

    /// <summary>
    /// A trigger stamped from the fake clock.
    /// </summary>
    /// <remarks>
    /// Never from the wall clock. A trigger is claimable once its lease has expired, and a new one's lease is
    /// its creation time — so a row stamped with the real time while the store reads a fixed one is claimable
    /// or not depending on what time of day the suite happens to run.
    /// </remarks>
    private WorkflowTrigger NewTrigger(string partitionKey = "user-1") =>
        TestTrigger.Create(partitionKey, createdAt: _clock.GetUtcNow());

    /// <summary>
    /// Two triggers for one partition, returned oldest first.
    /// </summary>
    /// <remarks>
    /// Sorted rather than assumed. Version 7 identifiers order by the millisecond they were minted in and
    /// randomly within it, so two triggers created back to back are not reliably in creation order — and
    /// "oldest" here means the smaller identifier, which is what the claim actually sorts by.
    /// </remarks>
    private (WorkflowTrigger Older, WorkflowTrigger Newer) OrderedPair(string partitionKey)
    {
        var pair = new[] { NewTrigger(partitionKey), NewTrigger(partitionKey) }
            .OrderBy(trigger => trigger.Id)
            .ToArray();

        return (pair[0], pair[1]);
    }

    private async Task SeedAsync(params WorkflowTrigger[] triggers)
    {
        await using var context = new TriggerTestContext(_options);
        context.WorkflowTriggers.AddRange(triggers);
        await context.SaveChangesAsync(TestContext.CancellationTokenSource.Token);
    }

    private async Task<IReadOnlyList<WorkflowTrigger>> ClaimAsync(int batchSize, TimeSpan lease)
    {
        await using var context = new TriggerTestContext(_options);
        return await new EfWorkflowTriggerStore<TriggerTestContext>(context, _clock)
            .ClaimAsync(batchSize, lease, TestContext.CancellationTokenSource.Token);
    }

    private async Task<WorkflowTrigger?> ReadAsync(Guid id)
    {
        await using var context = new TriggerTestContext(_options);
        return await context.WorkflowTriggers.AsNoTracking()
            .SingleOrDefaultAsync(trigger => trigger.Id == id, TestContext.CancellationTokenSource.Token);
    }

    public required TestContext TestContext { get; set; }
}

/// <summary>A clock the tests move by hand, so leases expire without anything sleeping.</summary>
internal sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
