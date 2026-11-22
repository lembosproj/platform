using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// What a run's tool works from is recorded when the run is asked for: a module's state at its subject's address and
/// the accounts it was given, a chart's release named once by the Orchestrator (ADR012).
/// </summary>
[TestClass]
public class RunToolContextTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: the release is what output mappings read as release.name; named by the subject, a rename between a plan and
    // its apply would have installed a second release beside the first.
    [TestMethod]
    public async Task AChart_IsInstalledUnderItsSubjectsName_AndALevelUnderItsEnvironmentsAndSlots()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var subject = EntityRef.To(CatalogEntityTypes.Component, scenario.Component.Id);

        // When
        var component = HelmReleaseResolver.For(
            InstanceType.Component, subject, "checkout", scenario.Environment, scenario.SlotName, scenario.ExecutionTarget);
        var slot = HelmReleaseResolver.For(
            InstanceType.Slot, subject, null, scenario.Environment, scenario.SlotName, scenario.ExecutionTarget);

        // Then
        Assert.AreEqual(new HelmContext("checkout", scenario.SlotName), component);
        Assert.AreEqual($"{scenario.Environment.Name.Name}-{scenario.SlotName}", slot.Release);
    }
}
