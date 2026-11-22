using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.ReadStores.Governance;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Governance;

/// <summary>
/// The audit trail's retention through its handlers (ADR003): which entries are due, removing a batch, the entry each
/// batch leaves, the floor, and a platform that keeps everything.
/// </summary>
[TestClass]
public class AuditRetentionTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly AuditRetention AYear = new(TimeSpan.FromDays(365));

    private OrchestratorDatabase _database = null!;
    private Guid _sweep;

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        _sweep = TestData.SeedPrincipals(_database.Context).Actor.Id;
    }

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>Entries recorded at the given instants, each about an entity of its own.</summary>
    private Task<IReadOnlyList<Guid>> RecordedAtAsync(params DateTimeOffset[] instants) =>
        RecordedAsync(instants.Select(at => (Guid.CreateVersion7(), "component", at)).ToArray());

    /// <summary>Entries about the given entities, recorded at the given instants.</summary>
    private async Task<IReadOnlyList<Guid>> RecordedAsync(params (Guid Entity, string Type, DateTimeOffset At)[] recorded)
    {
        var instants = recorded.Select(entry => entry.At).ToArray();
        var entries = recorded
            .Select(entry => new AuditLog(entry.Entity, entry.Type, $"{entry.Type}-changed", null, null,
                description: "Changed"))
            .ToList();

        _database.Context.AuditLog.AddRange(entries);
        await _database.Context.SaveChangesAsync();

        // The constructor stamps the moment it runs; a trail a year old is set rather than waited for.
        foreach (var (entry, at) in entries.Zip(instants))
            _database.Context.Entry(entry).Property(e => e.Timestamp).CurrentValue = at;

        await _database.Context.SaveChangesAsync();
        return [.. entries.Select(entry => entry.Id)];
    }

    private async Task<IReadOnlyList<Guid>> DueAsync(AuditRetention retention, int take = AuditRetention.MaxBatch)
    {
        await using var context = _database.NewContext();

        return await new ListAuditEntriesPastRetentionQueryHandler(new AuditLogReadStore(context), retention, new At(Now))
            .Handle(new ListAuditEntriesPastRetentionQuery(take), CancellationToken.None);
    }

    private async Task<int> RemoveAsync(AuditRetention retention, IReadOnlyList<Guid> ids)
    {
        await using var context = _database.NewContext();

        var removed = await new RemoveAuditEntriesPastRetentionCommandHandler(
                new AuditLogRepository(context), retention, new TestPrincipal(_sweep), new At(Now))
            .Handle(new RemoveAuditEntriesPastRetentionCommand(ids), CancellationToken.None);

        await context.SaveChangesAsync();
        return removed;
    }

    private async Task<List<AuditLog>> TrailAsync()
    {
        await using var context = _database.NewContext();
        return await context.AuditLog.AsNoTracking().ToListAsync();
    }

    // Why: the boundary, in SQL as well as in the domain. "Older than a year" leaves the entry that is exactly a year
    // old, and the sweep lists the oldest first so each batch is the next stretch of the trail's beginning.
    [TestMethod]
    public async Task TheSweep_ListsWhatIsOlderThanTheAge_OldestFirst_AndNotTheEntryAtTheCutoff()
    {
        // Given
        var cutoff = Now.AddDays(-365);
        var ids = await RecordedAtAsync(cutoff.AddDays(-2), cutoff.AddDays(-1), cutoff, cutoff.AddDays(1));

        // When
        var due = await DueAsync(AYear);

        // Then
        Assert.AreSequenceEqual(new[] { ids[0], ids[1] }, due.ToArray());
    }

    // Why: the point of the sweep — the entries go, and the trail says where it now starts, in the same commit, under
    // the account that asked.
    [TestMethod]
    public async Task RemovingABatch_LeavesOneEntrySayingHowManyWentAndUnderWhichCutoff()
    {
        // Given
        var cutoff = Now.AddDays(-365);
        var ids = await RecordedAtAsync(cutoff.AddDays(-30), cutoff.AddDays(-20), cutoff.AddDays(-10));

        // When
        var removed = await RemoveAsync(AYear, await DueAsync(AYear));

        // Then
        Assert.AreEqual(3, removed);
        var trail = await TrailAsync();
        Assert.IsFalse(trail.Any(entry => ids.Contains(entry.Id)), "The entries retention made due are still there.");

        var record = trail.Single(entry => entry.EventName == "audit-entries-removed");
        Assert.AreEqual(AuditLog.TrailId, record.EntityId);
        Assert.AreEqual(_sweep, record.ActorId);
        Assert.AreEqual(
            "Removed three entries recorded before 23 Oct 2025, 12:00 UTC; kept for 365 days", record.Description);
    }

    // Why: idempotent by state. An activity retried after its commit sends the same ids; they are gone, so nothing
    // goes and nothing is recorded — a second record would say the batch went twice.
    [TestMethod]
    public async Task ABatchSentAgain_RemovesAndRecordsNothing()
    {
        // Given
        var cutoff = Now.AddDays(-365);
        var ids = await RecordedAtAsync(cutoff.AddDays(-30), cutoff.AddDays(-20));
        await RemoveAsync(AYear, ids);

        // When
        var removed = await RemoveAsync(AYear, ids);

        // Then
        Assert.AreEqual(0, removed);
        Assert.AreEqual(1, (await TrailAsync()).Count(entry => entry.EventName == "audit-entries-removed"));
    }

    // Why: the age is the Orchestrator's. A caller holding the sweep's permission cannot remove an entry early by
    // naming it — not even the one exactly at the cutoff.
    [TestMethod]
    public async Task ABatchWithAnEntryNotYetDue_IsRefusedWhole()
    {
        // Given
        var cutoff = Now.AddDays(-365);
        var ids = await RecordedAtAsync(cutoff.AddDays(-30), cutoff);

        // When / Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RemoveAsync(AYear, ids));
        Assert.AreEqual(2, (await TrailAsync()).Count(entry => ids.Contains(entry.Id)));
    }

    // Why: the floor is per entity, so a component quiet for a year keeps its newest entries on its Audit tab — while a
    // workflow's or a group execution's entries go with the age, because one is made per piece of work, none reaches
    // the floor, and a floor over them would keep most of the trail. The SQL reads the domain's list, so both sides
    // agree on which.
    [TestMethod]
    public async Task TheFloor_KeepsEachEntitysNewest_AndLeavesWorkflowsToTheAge()
    {
        // Given — a component and a group execution with four entries past the age each, a workflow with two, and a
        // floor of two.
        var cutoff = Now.AddDays(-365);
        var component = Guid.CreateVersion7();
        var execution = Guid.CreateVersion7();
        var workflow = Guid.CreateVersion7();
        var ids = await RecordedAsync(
            (component, "component", cutoff.AddDays(-40)), (component, "component", cutoff.AddDays(-30)),
            (component, "component", cutoff.AddDays(-20)), (component, "component", cutoff.AddDays(-10)),
            (execution, "group-execution", cutoff.AddDays(-35)), (execution, "group-execution", cutoff.AddDays(-25)),
            (execution, "group-execution", cutoff.AddDays(-15)), (execution, "group-execution", cutoff.AddDays(-5)),
            (workflow, "workflow", cutoff.AddDays(-38)), (workflow, "workflow", cutoff.AddDays(-12)));
        var floored = new AuditRetention(TimeSpan.FromDays(365), KeepPerEntity: 2);

        // When
        var due = await DueAsync(floored);
        var removed = await RemoveAsync(floored, due);

        // Then — the component's two oldest and every one of the group execution's and the workflow's, oldest first.
        Assert.AreSequenceEqual(
            new[] { ids[0], ids[8], ids[4], ids[1], ids[5], ids[6], ids[9], ids[7] }, due.ToArray());
        Assert.AreEqual(8, removed);
        Assert.IsEmpty(await DueAsync(floored));
    }

    // Why: the floor is the Orchestrator's, like the age. A caller holding the sweep's permission cannot remove an
    // entity's newest entries by naming them.
    [TestMethod]
    public async Task ABatchWithAnEntryTheFloorKeeps_IsRefusedWhole()
    {
        // Given
        var cutoff = Now.AddDays(-365);
        var component = Guid.CreateVersion7();
        var ids = await RecordedAsync(
            (component, "component", cutoff.AddDays(-30)), (component, "component", cutoff.AddDays(-20)));

        // When / Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() =>
            RemoveAsync(new AuditRetention(TimeSpan.FromDays(365), KeepPerEntity: 2), ids));
        Assert.AreEqual(2, (await TrailAsync()).Count(entry => ids.Contains(entry.Id)));
    }

    // Why: zero keeps everything. Nothing is listed, and the page is told nothing is removed, so it says nothing and
    // its calendar reaches back as far as the trail does.
    [TestMethod]
    public async Task WithRetentionOff_NothingIsDue_AndThePageIsToldSo()
    {
        // Given
        await RecordedAtAsync(Now.AddYears(-5));

        // When
        var due = await DueAsync(AuditRetention.KeepForever);

        await using var context = _database.NewContext();
        var kept = await new GetAuditRetentionQueryHandler(
                new AuditLogReadStore(context), AuditRetention.KeepForever, new At(Now))
            .Handle(new GetAuditRetentionQuery(), CancellationToken.None);

        // Then
        Assert.IsEmpty(due);
        Assert.IsNull(kept.Notice);
        Assert.IsNull(kept.Since);
    }

    // Why: the page renders what the server says rather than knowing the setting. With the floor keeping an entity's
    // entries from before the cutoff, the page's calendar has to reach back to them, or it hides entries that are there.
    [TestMethod]
    public async Task ThePageIsTold_WhatIsKept_AndHowFarBackTheTrailReaches()
    {
        // Given
        var oldest = Now.AddDays(-500);
        await RecordedAtAsync(oldest);

        // When
        await using var context = _database.NewContext();
        var kept = await new GetAuditRetentionQueryHandler(
                new AuditLogReadStore(context), new AuditRetention(TimeSpan.FromDays(365), 100), new At(Now))
            .Handle(new GetAuditRetentionQuery(), CancellationToken.None);

        // Then
        Assert.AreEqual(
            "Entries older than 365 days are removed, though everything but workflows, group executions and artifacts keeps its "
            + "newest 100",
            kept.Notice);
        Assert.AreEqual(Now.AddDays(-365), kept.Cutoff);
        Assert.AreEqual(oldest, kept.Since);
    }

    // Why: what an entry reads as is written with it, from the event and the aggregate as they were — so a rename
    // later cannot change what an earlier entry says, and the log names a thing that has since gone.
    [TestMethod]
    public async Task ACommit_WritesEachEntrysSentence_AndTheEntitysName()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(_database.Context, "-2");
        var system = TestData.SoftwareSystem(owner.Id, actor.Id, "storefront");

        // When
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();

        // Then
        var created = (await TrailAsync()).Single(entry => entry.EntityId == system.Id);
        Assert.AreEqual("Created as storefront", created.Description);
        Assert.AreEqual("default/storefront", created.EntityName);
    }

    private sealed class At(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
