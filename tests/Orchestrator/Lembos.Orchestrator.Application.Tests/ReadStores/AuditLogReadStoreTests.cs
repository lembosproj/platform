using GreenDonut.Data;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Governance;

namespace Lembos.Orchestrator.Application.Tests.ReadStores;

/// <summary>
/// What a trail read by subject contains.
/// </summary>
/// <remarks>
/// A component's specs, runs, releases and workload instances are aggregates of their own, each writing audit
/// entries under its own id — so "what happened to this component" read from its id alone was the renames, and
/// the deployment it was being asked about was somebody else's history. The subject filter is a union of
/// subqueries over converted reference columns, which is the type of query that compiles and then fails to
/// translate; SQLite is enough to find that out.
/// </remarks>
[TestClass]
public class AuditLogReadStoreTests
{
    /// <summary>One page that holds every row these tests make.</summary>
    private static readonly PagingArguments Everything = new(50);

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: the point. A spec's entry belongs to the component's trail, and another component's does not.
    [TestMethod]
    public async Task ListAsync_BySubject_IncludesTheSubjectAndWhatIsDeliveredForIt()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        var component = TestData.Component(owner.Id, actor.Id, system.Id, "checkout-api");
        var other = TestData.Component(owner.Id, actor.Id, system.Id, "billing");
        _database.Context.SoftwareSystems.Add(system);
        _database.Context.Components.AddRange(component, other);

        var spec = new InstanceSpec(
            InstanceSpecType.Component, EntityRef.To(CatalogEntityTypes.Component, component.Id), owner.Id, actor.Id);
        var otherSpec = new InstanceSpec(
            InstanceSpecType.Component, EntityRef.To(CatalogEntityTypes.Component, other.Id), owner.Id, actor.Id);
        _database.Context.InstanceSpecs.AddRange(spec, otherSpec);

        // The entries are the ones the commit writes from each aggregate's own creation event — the same
        // path production takes, so what is asserted is which of them a subject read returns.
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new AuditLogReadStore(reading);

        var trail = await store.ListAsync(new ListAuditLogFilter(SubjectType: "component", SubjectId: component.Id), Everything);
        var entities = trail.Items.Select(entry => entry.EntityId).ToHashSet();

        Assert.Contains(component.Id, entities, "The subject's own entries are missing from its trail.");
        Assert.Contains(spec.Id, entities, "The spec declared for the subject is missing from its trail.");
        Assert.DoesNotContain(other.Id, entities, "Another component's entries leaked into this trail.");
        Assert.DoesNotContain(otherSpec.Id, entities, "Another component's spec leaked into this trail.");
        Assert.AreEqual(entities.Count, trail.Items.Select(entry => entry.EntityId).Distinct().Count());
    }

    // Why: the subject alone, when nothing has been delivered for it yet, is still a trail — and the union of
    // empty subqueries must not read as "no entries".
    [TestMethod]
    public async Task ListAsync_BySubject_WithNothingDeliveredYet_IsTheSubjectsOwnTrail()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        var component = TestData.Component(owner.Id, actor.Id, system.Id);
        _database.Context.SoftwareSystems.Add(system);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var trail = await new AuditLogReadStore(reading)
            .ListAsync(new ListAuditLogFilter(SubjectType: "component", SubjectId: component.Id), Everything);

        Assert.IsGreaterThan(0, trail.TotalCount ?? 0, "Creating the component wrote nothing a subject read finds.");
        Assert.IsTrue(trail.Items.All(entry => entry.EntityId == component.Id));
    }

    // Why: the entity filter is unchanged by the subject one — a page that asks for one entity still gets one.
    [TestMethod]
    public async Task ListAsync_ByEntity_IsStillTheOneEntity()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        var component = TestData.Component(owner.Id, actor.Id, system.Id);
        _database.Context.SoftwareSystems.Add(system);
        _database.Context.Components.Add(component);
        var spec = new InstanceSpec(
            InstanceSpecType.Component, EntityRef.To(CatalogEntityTypes.Component, component.Id), owner.Id, actor.Id);
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var trail = await new AuditLogReadStore(reading).ListAsync(new ListAuditLogFilter(EntityId: component.Id), Everything);

        Assert.IsGreaterThan(0, trail.TotalCount ?? 0);
        Assert.IsTrue(trail.Items.All(entry => entry.EntityId == component.Id), "The spec's entries came back for the entity alone.");
    }

    // Why: the Event filter offers each event the trail holds and narrows to any it sets. The counts set its own
    // events aside, or picking one event would leave it the only choice and the reader could not add a second.
    [TestMethod]
    public async Task EventNames_NarrowToAnyOfThem_AndTheCountsStillOfferEveryEvent()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        var component = TestData.Component(owner.Id, actor.Id, system.Id);
        _database.Context.SoftwareSystems.Add(system);
        _database.Context.Components.Add(component);
        var spec = new InstanceSpec(
            InstanceSpecType.Component, EntityRef.To(CatalogEntityTypes.Component, component.Id), owner.Id, actor.Id);
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new AuditLogReadStore(reading);
        var whole = new ListAuditLogFilter(SubjectType: "component", SubjectId: component.Id);

        var counts = await store.CountByEventAsync(whole);
        Assert.IsGreaterThan(1, counts.Count, "The trail should hold more than one event for this test to mean anything.");
        Assert.AreEqual((await store.ListAsync(whole, Everything)).TotalCount, counts.Sum(count => count.Count));

        var picked = counts[0].EventName;
        var narrowed = await store.ListAsync(whole with { EventNames = [picked] }, Everything);
        Assert.AreEqual(counts[0].Count, narrowed.TotalCount);
        Assert.IsTrue(narrowed.Items.All(entry => entry.EventName == picked));

        var countsWhilePicked = await store.CountByEventAsync(whole with { EventNames = [picked] });
        Assert.HasCount(counts.Count, countsWhilePicked);
    }
}
