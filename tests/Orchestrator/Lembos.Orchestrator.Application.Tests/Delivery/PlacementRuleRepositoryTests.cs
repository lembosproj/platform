using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// PlacementRule's persistence. It lives in Delivery rather than Governance now, which leaves Governance as
/// gates plus the audit log and removes the Governance→Delivery type dependency the resolver used to carry.
/// <para>
/// The repository returns the candidate set in a stable order and nothing more: <b>precedence is the
/// resolver's</b>, which compares specificity before priority. Ordering by specificity here would put the
/// same decision in two places, and SQL cannot compute it anyway.
/// </para>
/// </summary>
[TestClass]
public class PlacementRuleRepositoryTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: both selectors and the topology are owned types holding converted JSON lists. Losing any of them
    // would make a rule match everything, match nothing, or place a different number of instances — all
    // silently.
    [TestMethod]
    public async Task PlacementRule_RoundTripsBothSelectorsAndItsTopology()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var systemId = Guid.CreateVersion7();
        var environmentId = Guid.CreateVersion7();

        var rule = TestData.PlacementRule(owner.Id, actor.Id, "payments-to-prod-de",
            workload: new WorkloadSelector(
                null,
                EntityRef.To(CatalogEntityTypes.SoftwareSystem, systemId),
                null,
                EntityRef.To("group", owner.Id),
                BlueprintType.Component),
            environment: new EnvironmentSelector(
                EntityRef.To(DeliveryEntityTypes.Environment, environmentId),
                EnvironmentType.Dedicated,
                EnvironmentStage.Production),
            allowedSlots:
            [
                SlotReference.In(environmentId, "de-north"),
                SlotReference.In(environmentId, "de-south")
            ]);

        _database.Context.PlacementRules.Add(rule);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.PlacementRules.SingleAsync(candidate => candidate.Id == rule.Id);

        Assert.AreEqual(systemId, stored.WorkloadSelector.SystemRef?.Id);
        Assert.AreEqual(owner.Id, stored.WorkloadSelector.OwnerRef?.Id);
        Assert.AreEqual(BlueprintType.Component, stored.WorkloadSelector.BlueprintType);

        Assert.AreEqual(environmentId, stored.EnvironmentSelector.EnvironmentRef?.Id);
        Assert.AreEqual(EnvironmentType.Dedicated, stored.EnvironmentSelector.EnvironmentType);
        Assert.AreEqual(EnvironmentStage.Production, stored.EnvironmentSelector.Stage);

        Assert.AreSequenceEqual(
            [SlotReference.In(environmentId, "de-north"), SlotReference.In(environmentId, "de-south")],
            [.. stored.AllowedSlots]);
    }

    // Why: a Deny rule is how "every domain except payments" is written, so the mode has to survive the
    // round trip — a deny read back as an allow would admit exactly what it was written to refuse.
    [TestMethod]
    public async Task PlacementRule_RoundTripsADeny()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        // No slot list: a Deny refuses one, because nothing it turns away has slots to restrict.
        var rule = TestData.PlacementRule(owner.Id, actor.Id, "no-payments-in-shared",
            mode: PlacementMode.Deny);

        _database.Context.PlacementRules.Add(rule);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.PlacementRules.SingleAsync(candidate => candidate.Id == rule.Id);

        Assert.AreEqual(PlacementMode.Deny, stored.Mode);
        Assert.IsFalse(stored.Admits);
        Assert.IsEmpty(stored.AllowedSlots);
    }

    // Why: priority is ordered in SQL so equally specific rules sort stably rather than by row order, and
    // the name breaks the remaining ties — otherwise a deliberate fallback could be shadowed by whichever
    // row happened to be inserted first.
    [TestMethod]
    public async Task PlacementRuleRepository_GetActive_OrdersByPriorityThenName()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);

        var fallback = TestData.PlacementRule(owner.Id, actor.Id, "any-fallback", priority: 5);
        var preferred = TestData.PlacementRule(owner.Id, actor.Id, "prod-de", priority: 90);
        var middle = TestData.PlacementRule(owner.Id, actor.Id, "any", priority: 10);

        _database.Context.PlacementRules.AddRange(fallback, preferred, middle);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var ordered = await new PlacementRuleRepository(reading).GetActiveAsync();

        Assert.AreSequenceEqual(
            [preferred.Id, middle.Id, fallback.Id], [.. ordered.Select(rule => rule.Id)]);
    }

    // Why: a suspended rule must not reach the resolver at all. If it did, suspending one would change
    // nothing about where work may land.
    [TestMethod]
    public async Task PlacementRuleRepository_GetActive_ExcludesSuspendedAndArchived()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var active = TestData.PlacementRule(owner.Id, actor.Id, "active");
        var suspended = TestData.PlacementRule(owner.Id, actor.Id, "suspended");
        var archived = TestData.PlacementRule(owner.Id, actor.Id, "archived");
        suspended.Suspend("under review", actor.Id);
        archived.Archive("replaced", actor.Id);

        _database.Context.PlacementRules.AddRange(active, suspended, archived);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var ordered = await new PlacementRuleRepository(reading).GetActiveAsync();

        Assert.HasCount(1, ordered);
        Assert.AreEqual(active.Id, ordered.Single().Id);
    }

    [TestMethod]
    public async Task PlacementRuleRepository_GetByStatus_FindsTheSuspendedOnes()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var active = TestData.PlacementRule(owner.Id, actor.Id, "active");
        var suspended = TestData.PlacementRule(owner.Id, actor.Id, "suspended");
        suspended.Suspend("under review", actor.Id);

        _database.Context.PlacementRules.AddRange(active, suspended);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var found = await new PlacementRuleRepository(reading)
            .GetByStatusAsync(PlacementRuleStatus.Suspended);

        Assert.AreEqual(suspended.Id, found.Single().Id);
    }
}
