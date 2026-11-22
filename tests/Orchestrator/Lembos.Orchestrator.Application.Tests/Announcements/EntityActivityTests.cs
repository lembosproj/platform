using Lembos.Core.Activity;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Announcements;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Tests.Announcements;

/// <summary>
/// What a watching page is told when an aggregate changes.
/// </summary>
/// <remarks>
/// Asserted against the DbContext rather than the subscription, because this is the half that decides
/// <em>whether</em> there is anything to announce and what it says. Where it goes is the transport's
/// question, and the Api tests keep the topic names in agreement.
/// <para>
/// Untested once, which is how a whole run type came to announce nothing at all: the collector scanned
/// resource runs and a rollout moving published silently nothing. Now every aggregate announces, and the
/// cases here are the ones a page cannot do without.
/// </para>
/// </remarks>
[TestClass]
public class EntityActivityTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private static IReadOnlyList<EntityActivity> Drain(OrchestratorDatabase database) =>
        ((IEntityActivitySource)database.Context).DrainActivity();

    // Why: a workflow's sheet and its subject's page watch the same group execution from opposite ends. One
    // announcement has to name both as parents, or the transport cannot deliver to both and one of the two goes dark.
    [TestMethod]
    public async Task AGroupExecutionArriving_IsAnnouncedOnItsWorkflowAndItsSubject()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var (provision, execution) = scenario.NewSlotPreview();
        _database.Context.Workflows.Add(provision);
        _database.Context.GroupExecutions.Add(execution);

        await _database.Context.SaveChangesAsync();

        var activity = Drain(_database).Single(moved => moved.Id == execution.Id);
        Assert.AreEqual(AutomationEntityTypes.GroupExecution, activity.Type);
        Assert.AreEqual(EntityChanges.Created, activity.Change);
        Assert.Contains(provision.Id, activity.Parents);
        Assert.Contains(scenario.Environment.Id, activity.Parents);
    }

    // Why: the version is what lets a page already showing it skip the re-read. It has to be the one a read
    // after the commit will see, or the page skips a change it has not got.
    [TestMethod]
    public async Task TheVersionAnnounced_IsTheOneAReadWillSee()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        Drain(_database);

        scenario.Environment.PublishNewVersion(
            "1.1.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(scenario.ExecutionTarget.ToRef()), null, false, null, null, null, null,
            scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        var activity = Drain(_database).Single();
        Assert.AreEqual(scenario.Environment.Id, activity.Id);
        Assert.AreEqual(scenario.Environment.ConcurrencyToken, activity.ConcurrencyToken);
        Assert.AreEqual(EntityChanges.Changed, activity.Change);
    }

    // Why: a step's move is what the worker writes, and the group execution's token moves with it. That is what
    // makes a step starting move the page — and it is easy to lose by "tidying" Touch out of the step transitions.
    [TestMethod]
    public async Task AStepStarting_AnnouncesTheGroupExecutionItBelongsTo()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var (provision, execution) = scenario.NewSlotPreview();
        _database.Context.Workflows.Add(provision);
        _database.Context.GroupExecutions.Add(execution);
        await _database.Context.SaveChangesAsync();
        Drain(_database);

        execution.StartStep(InstanceWorkflow.Keys.Resolve, null);
        await _database.Context.SaveChangesAsync();

        var activity = Drain(_database).Single();
        Assert.AreEqual(execution.Id, activity.Id);
        Assert.AreEqual(EntityChanges.Changed, activity.Change);
    }

    // Why: drained rather than read, so one commit's activity is announced once. A second announcement
    // makes every watching page re-read twice for one change.
    [TestMethod]
    public async Task ActivityIsDrained_SoOneCommitIsAnnouncedOnce()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        Drain(_database);

        scenario.Environment.PublishNewVersion(
            "1.1.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(scenario.ExecutionTarget.ToRef()), null, false, null, null, null, null,
            scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        Assert.HasCount(1, Drain(_database));
        Assert.IsEmpty(Drain(_database));
    }

    // Why: a run completes, and what it built is recorded on the slot's realisation a moment later in a
    // save of its own. A page that re-read only when a run moved read the slot just before it changed —
    // so the realisation's own changes are announced, on its environment.
    [TestMethod]
    public async Task ARealisationChanging_IsAnnouncedOnItsEnvironment()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        Drain(_database);

        scenario.SlotInstance.RecordHealthCheck(
            HealthStatus.Degraded, "probe", DateTimeOffset.UtcNow, scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        var activity = Drain(_database).Single();
        Assert.AreEqual(DeliveryEntityTypes.EnvironmentInstance, activity.Type);
        Assert.AreEqual(scenario.SlotInstance.Id, activity.Id);
        Assert.Contains(scenario.Environment.Id, activity.Parents);
    }

    // Why: a list that filters out archived rows cannot learn from the rows it follows that one of them
    // left, nor that one came back. The change is what tells it, and it is the only thing that does.
    [TestMethod]
    public async Task ArchivingAndRestoring_SaySo()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        Drain(_database);

        scenario.Component.Archive(scenario.ActorId);
        await _database.Context.SaveChangesAsync();
        var archived = Drain(_database).Single(moved => moved.Id == scenario.Component.Id);

        scenario.Component.Restore(scenario.ActorId);
        await _database.Context.SaveChangesAsync();
        var restored = Drain(_database).Single(moved => moved.Id == scenario.Component.Id);

        Assert.AreEqual(CatalogEntityTypes.Component, archived.Type);
        Assert.AreEqual(EntityChanges.Archived, archived.Change);
        Assert.AreEqual(EntityChanges.Restored, restored.Change);
        Assert.IsTrue(restored.ConcurrencyToken > archived.ConcurrencyToken);
    }

    // Why: the component's page draws it under its system, and the system's page lists it. Both have to
    // hear when it changes, and neither should have to know about the other.
    [TestMethod]
    public async Task AComponentChanging_IsAnnouncedOnItsSystemAndItsOwner()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        Drain(_database);

        scenario.Component.Rename(QualifiedName.Default("renamed"), scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        var activity = Drain(_database).Single(moved => moved.Id == scenario.Component.Id);
        Assert.Contains(scenario.Component.SoftwareSystemId, activity.Parents);
        Assert.Contains(scenario.Component.OwnerId, activity.Parents);
        Assert.DoesNotContain(scenario.Component.Id, activity.Parents);
    }
}
