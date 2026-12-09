using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// The state Lembos keeps, as pages read it: for a slot, its foundation, and a component's or a resource's instance.
/// </summary>
[TestClass]
public class StateFileReadStoreTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: an instance's page shows the state its work writes. Read at another address, it would show another subject's
    // state as this one's, or none where its work has written one.
    [TestMethod]
    public async Task AWorkloadsState_IsTheOneAtTheAddressItsWorkWrites()
    {
        // Given
        var environmentId = Guid.CreateVersion7();
        var subjectId = Guid.CreateVersion7();
        var kept = new StateFile(StateAddressResolver.AddressOf(InstanceType.Component, environmentId, "eu-west", subjectId), null);
        _database.Context.StateFiles.Add(kept);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new StateFileReadStore(reading);

        // When
        var found = await store.GetForWorkloadAsync(environmentId, "eu-west", subjectId);
        var elsewhere = await store.GetForWorkloadAsync(environmentId, "eu-north", subjectId);
        var another = await store.GetForWorkloadAsync(environmentId, "eu-west", Guid.CreateVersion7());

        // Then
        Assert.AreEqual(kept.Id, found?.Id);
        Assert.IsNull(elsewhere);
        Assert.IsNull(another);
    }

    // Why: a slot's list showed the foundation's state too, every slot repeating what they share, and named each state by
    // the ids its address is made of. A slot's list is its own level and what is placed there, each said by name; the
    // foundation's is read on its own.
    [TestMethod]
    public async Task ASlotsList_LeavesTheFoundationOut_AndNamesWhatEachStateKeeps()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var environmentId = scenario.Environment.Id;
        var foundation = new StateFile(StateAddressResolver.AddressOf(InstanceType.Foundation, environmentId, "default", Guid.Empty), null);
        var slot = new StateFile(StateAddressResolver.AddressOf(InstanceType.Slot, environmentId, "default", Guid.Empty), null);
        var resource = new StateFile(
            StateAddressResolver.AddressOf(InstanceType.Resource, environmentId, "default", scenario.Resource.Id), null);
        _database.Context.StateFiles.AddRange(foundation, slot, resource);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new StateFileReadStore(reading);

        // When
        var listed = await store.ListForSlotAsync(environmentId, "default");
        var shared = await store.GetForFoundationAsync(environmentId);

        // Then
        Assert.AreSequenceEqual(
            [(InstanceType.Resource, scenario.Resource.Name.ToString()), (InstanceType.Slot, (string?)null)],
            [.. listed.OrderBy(file => file.Instance!.InstanceType).Select(file => (file.Instance!.InstanceType, file.Instance.SubjectName))]);
        Assert.AreEqual(foundation.Id, shared?.Id);
        Assert.AreEqual(InstanceType.Foundation, shared?.Instance?.InstanceType);
    }
}
