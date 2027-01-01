using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.Overview;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.ReadStores.Catalog;
using Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>A component or a resource in one answer: what it is, and what stands at each place it is placed.</summary>
[TestClass]
public class EntityOverviewTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<IReadOnlyList<PlacementOverviewModel>> PlacementsAsync(Guid subjectId)
    {
        await using var reading = _database.NewContext();
        return await new ListPlacementOverviewsQueryHandler(
                new WorkloadInstanceReadStore(reading), new GroupExecutionReadStore(reading))
            .Handle(new ListPlacementOverviewsQuery(subjectId), CancellationToken.None);
    }

    [TestMethod]
    public async Task AComponentAndAResource_SayWhatTheyAre()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await using var reading = _database.NewContext();

        // When
        var component = await new GetComponentOverviewQueryHandler(new ComponentReadStore(reading))
            .Handle(new GetComponentOverviewQuery(scenario.Component.Id), CancellationToken.None);
        var resource = await new GetResourceOverviewQueryHandler(new ResourceReadStore(reading))
            .Handle(new GetResourceOverviewQuery(scenario.Resource.Id), CancellationToken.None);

        // Then
        Assert.AreEqual(("component", "default/checkout-api", scenario.OwnerId), (component?.Type, component?.Name, component?.OwnerId));
        Assert.IsNotNull(component?.Lifecycle);
        Assert.AreEqual(("resource", "default/checkout-db", scenario.OwnerId), (resource?.Type, resource?.Name, resource?.OwnerId));
        Assert.IsNull(resource?.Lifecycle);
    }

    // Why: the answer is read instead of the instances behind it, so it must say what runs there, not what was asked for.
    [TestMethod]
    public async Task APlacement_SaysWhatStandsThere()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        Assert.AreEqual(StandingStatus.NotBuilt, (await PlacementsAsync(scenario.Component.Id)).Single().Status);

        scenario.Placement.RecordDeployment(
            new Deployment(
                EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
                scenario.BlueprintVersionRef(), BlueprintToolType.Helm, new HelmContext("checkout", "default"), null,
                scenario.Artifact.ToRef(), null, null, null, []),
            rollsBack: false, scenario.ActorId);
        scenario.Placement.RecordHealthCheck(HealthStatus.Degraded, "probe", DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();

        // When
        var placement = (await PlacementsAsync(scenario.Component.Id)).Single();

        // Then
        Assert.AreEqual(scenario.Placement.Id, placement.InstanceId);
        Assert.AreEqual(scenario.Environment.Id, placement.EnvironmentId);
        Assert.AreEqual(scenario.SlotName, placement.SlotName);
        Assert.AreEqual(scenario.Artifact.Id, placement.ArtifactId);
        Assert.AreEqual("Degraded", placement.Health);
        Assert.IsNotNull(placement.DeployedAt);
    }

    // Why: a placement that was torn down stays as a record. Listed here, it reads as somewhere the component runs.
    [TestMethod]
    public async Task APlacementTornDown_IsLeftOut()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);

        // When
        scenario.Placement.StartTerminating("Not needed", scenario.ActorId);
        await _database.Context.SaveChangesAsync();
        Assert.HasCount(1, await PlacementsAsync(scenario.Component.Id));
        scenario.Placement.CompleteTermination(scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // Then
        Assert.IsEmpty(await PlacementsAsync(scenario.Component.Id));
    }
}
