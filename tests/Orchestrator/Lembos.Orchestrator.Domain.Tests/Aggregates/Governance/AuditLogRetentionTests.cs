using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Governance;

/// <summary>Retention removing audit entries: what is due, what is kept, and what the trail says about it (ADR003).</summary>
[TestClass]
public class AuditLogRetentionTests
{
    private static readonly TimeSpan AYear = TimeSpan.FromDays(365);

    private static readonly IReadOnlyDictionary<Guid, int> NoneNewer = new Dictionary<Guid, int>();

    private static AuditLog Entry(string entityType = "component") =>
        new(Guid.CreateVersion7(), entityType, $"{entityType}-created", null, null, description: "Created as payments");

    // Why: "entries older than a year are removed" — the entry that is exactly a year old is not older than a year.
    // Removed, it would be the one entry a reader could still expect to find.
    [TestMethod]
    public void AnEntryExactlyAtTheCutoff_IsKept_AndOneBeforeItIsDue()
    {
        // Given
        var entry = Entry();
        var atTheCutoff = entry.Timestamp + AYear;

        // When / Then
        Assert.IsFalse(entry.IsPastRetention(atTheCutoff - AYear));
        Assert.IsTrue(entry.IsPastRetention(atTheCutoff - AYear + TimeSpan.FromTicks(1)));
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            AuditLog.RemovePastRetention([entry], NoneNewer, AYear, atTheCutoff, keepPerEntity: 0, removedById: null));
    }

    // Why: the trail has to say where it starts. A batch that went without an entry of its own would read as entries
    // that were never written.
    [TestMethod]
    public void RemovingABatch_RaisesOneRecordOfIt()
    {
        // Given
        var older = Entry();
        var newer = Entry();
        var now = newer.Timestamp + AYear + TimeSpan.FromSeconds(1);
        var sweep = Guid.CreateVersion7();

        // When
        var removed = AuditLog.RemovePastRetention([older, newer], NoneNewer, AYear, now, keepPerEntity: 0, sweep);

        // Then
        Assert.AreEqual(2, removed);
        var record = (AuditEntriesRemovedDomainEvent)new[] { older, newer }
            .SelectMany(entry => entry.DomainEvents ?? [])
            .Single();
        Assert.AreEqual(AuditLog.TrailId, record.EntityId);
        Assert.AreEqual(2, record.Count);
        Assert.AreEqual(sweep, record.RemovedById);
        Assert.StartsWith("Removed two entries recorded before ", record.Describe());
        Assert.EndsWith("; kept for 365 days", record.Describe());
    }

    // Why: the floor is per entity, so a quiet entity's Audit tab does not go blank on its anniversary. An entry among
    // its entity's newest is refused whole, so a sweep cannot thin the history it was told to keep.
    [TestMethod]
    public void AnEntryAmongItsEntitysNewest_IsKept_AndOneOlderThanThemGoes()
    {
        // Given
        var entry = Entry();
        var now = entry.Timestamp + AYear + TimeSpan.FromSeconds(1);

        // When / Then
        Assert.IsTrue(entry.IsKeptByFloor(newerOfItsEntity: 99, keepPerEntity: 100));
        Assert.IsFalse(entry.IsKeptByFloor(newerOfItsEntity: 100, keepPerEntity: 100));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => AuditLog.RemovePastRetention(
            [entry], new Dictionary<Guid, int> { [entry.Id] = 99 }, AYear, now, keepPerEntity: 100, removedById: null));
        Assert.AreEqual(1, AuditLog.RemovePastRetention(
            [entry], new Dictionary<Guid, int> { [entry.Id] = 100 }, AYear, now, keepPerEntity: 100, removedById: null));
        Assert.EndsWith(
            "; kept for 365 days, though each entity but a workflow, group execution or artifact keeps its newest 100",
            entry.DomainEvents!.Single().Describe());
    }

    // Why: one workflow (a release among them), group execution or artifact is made per piece of work or per build,
    // and none ever has a hundred entries. A floor over them would keep every entry they write — most of the trail — so
    // theirs go with the age alone.
    [TestMethod]
    [DataRow("workflow")]
    [DataRow("group-execution")]
    [DataRow("artifact")]
    public void APerDeliveryEntitysEntries_GoWithTheAge_WhateverTheFloor(string entityType)
    {
        // Given
        var entry = Entry(entityType);
        var now = entry.Timestamp + AYear + TimeSpan.FromSeconds(1);

        // When / Then
        Assert.IsFalse(entry.IsKeptByFloor(newerOfItsEntity: 0, keepPerEntity: 100));
        Assert.AreEqual(1, AuditLog.RemovePastRetention([entry], NoneNewer, AYear, now, 100, null));
    }

    // Why: zero keeps everything. A removal asked for with no age would otherwise compute a cutoff of now and find
    // every entry due.
    [TestMethod]
    public void WithRetentionOff_NothingIsDue()
    {
        var entry = Entry();

        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            AuditLog.RemovePastRetention([entry], NoneNewer, TimeSpan.Zero, DateTimeOffset.MaxValue, 0, null));
    }

    // Why: a sweep retried after its commit finds its entries gone. It must remove nothing and record nothing, or the
    // trail would say a batch went twice.
    [TestMethod]
    public void AnEmptyBatch_RemovesAndRecordsNothing()
    {
        Assert.AreEqual(0, AuditLog.RemovePastRetention([], NoneNewer, AYear, DateTimeOffset.UtcNow, 0, null));
    }

    // Why: the column is 512 characters, and a reason somebody typed is not bounded by the sentence around it.
    [TestMethod]
    public void ADescriptionLongerThanItsColumn_IsCutToFit()
    {
        var entry = new AuditLog(Guid.CreateVersion7(), "policy", "policy-archived", null, null,
            description: new string('x', 900));

        Assert.HasCount(AuditLog.DescriptionMaxLength, entry.Description!);
        Assert.EndsWith("…", entry.Description);
    }
}
