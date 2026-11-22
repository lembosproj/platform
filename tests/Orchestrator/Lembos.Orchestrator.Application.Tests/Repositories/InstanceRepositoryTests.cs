using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Repositories;

/// <summary>
/// Every type of instance is one table (ADR005), told apart by its type, with what two types say alike in one column.
/// </summary>
[TestClass]
public class InstanceRepositoryTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: a row read back as another type would carry another type's rules — a resource's instance allowed an
    // artifact, a slot read as a placement — and nothing would say so until it was acted on.
    [TestMethod]
    public async Task EachInstance_IsReadBackAsItsOwnType()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);

        // When
        await using var reading = _database.NewContext();
        var read = await reading.Instances.AsNoTracking().ToDictionaryAsync(instance => instance.Id);

        // Then
        Assert.IsInstanceOfType<SlotInstance>(read[scenario.SlotInstance.Id]);
        Assert.AreEqual(InstanceType.Slot, read[scenario.SlotInstance.Id].Type);
        var placement = Assert.IsInstanceOfType<ComponentInstance>(read[scenario.Placement.Id]);
        Assert.AreEqual(scenario.SlotName, placement.SlotName);
        Assert.AreEqual(scenario.SlotInstance.Id, placement.EnvironmentInstanceId);
    }

    // Why: a release entering a slot where a component is not placed yet makes the placement and moves it to the
    // release's build in one save. Marked modified, the new placement was updated where no row was yet, and the save
    // failed every time it was tried, so the release never got past its entry gate.
    [TestMethod]
    public async Task APlacementAddedAndChangedInOneSave_IsInserted()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placement = WorkloadInstance.For(
            InstanceType.Resource, scenario.Resource.ToRef(), scenario.Environment.ToRef(), scenario.SlotInstance.Id,
            scenario.SlotName, new DesiredState(scenario.BlueprintVersionRef(), null, null, null, null), scenario.OwnerId,
            scenario.ActorId);

        // When
        await using (var writing = _database.NewContext())
        {
            var workloads = new WorkloadInstanceRepository(writing);
            workloads.Add(placement);
            placement.SetDesiredState(
                new DesiredState(scenario.BlueprintVersionRef(), null, null, null, "{\"replicas\":2}"), scenario.ActorId);
            workloads.Update(placement);
            await writing.SaveChangesAsync();
        }

        // Then
        await using var reading = _database.NewContext();
        Assert.IsNotNull(await new WorkloadInstanceRepository(reading).GetAsync(placement.Id));
    }

    // Why: what was built through a target is in its place, so a target pointed elsewhere would leave it behind. Read
    // wrongly — another target's instances, or one through a provider missed — a move would be allowed that strands it.
    [TestMethod]
    public async Task AnInstance_StandsOnTheTargetsItWasBuiltThrough_AndNoOther()
    {
        // Given — deployed against one target, with a provider configured from a second
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var other = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());
        var unrelated = Guid.CreateVersion7();
        var recorded = new Deployment(
            EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
            scenario.Placement.Desired.BlueprintVersionRef, BlueprintToolType.Terraform,
            new TerraformContext(TerraformState.Platform, "env/eu/component", [new ProviderTarget("aws", "dns", other)]),
            scenario.ExecutionTarget.ToRef(), scenario.Artifact.ToRef(), null, null, null, null);

        await using (var writing = _database.NewContext())
        {
            var workloads = new WorkloadInstanceRepository(writing);
            var placement = (await workloads.GetAsync(scenario.Placement.Id))!;
            placement.RecordDeployment(recorded, rollsBack: false, scenario.ActorId);
            workloads.Update(placement);
            await writing.SaveChangesAsync();
        }

        // When
        await using var reading = _database.NewContext();
        var instances = new WorkloadInstanceRepository(reading);

        // Then
        Assert.AreEqual(scenario.Placement.Id, (await instances.GetStandingOnAsync(scenario.ExecutionTarget.Id)).Single().Id);
        Assert.AreEqual(scenario.Placement.Id, (await instances.GetStandingOnAsync(other.Id)).Single().Id);
        Assert.IsEmpty(await instances.GetStandingOnAsync(unrelated));
    }

    // Why: what stands is one JSON list beside its instance, its tool context one of its types. Any part read back
    // otherwise hands a teardown what it was built from for a state that is somewhere else, or a binding outputs it never published.
    [TestMethod]
    public async Task ADeployment_IsReadBackAsItWasRecorded()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var recorded = new Deployment(
            EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero), scenario.Placement.Desired.BlueprintVersionRef,
            BlueprintToolType.Terraform, new TerraformContext(TerraformState.Platform, "env/eu/component", []),
            scenario.ExecutionTarget.ToRef(), scenario.Artifact.ToRef(), null, null, """{"url":"https://checkout"}""",
            ["token"], InputsJson: """{"replicas":2}""");

        await using (var writing = _database.NewContext())
        {
            var workloads = new WorkloadInstanceRepository(writing);
            var placement = (await workloads.GetAsync(scenario.Placement.Id))!;
            placement.RecordDeployment(recorded, rollsBack: false, scenario.ActorId);
            workloads.Update(placement);
            await writing.SaveChangesAsync();
        }

        // When
        await using var reading = _database.NewContext();
        var read = (await new WorkloadInstanceRepository(reading).GetAsync(scenario.Placement.Id))!.Deployment!;

        // Then
        Assert.AreEqual(recorded.MadeBy, read.MadeBy);
        Assert.AreEqual(recorded.DeployedAt, read.DeployedAt);
        Assert.AreEqual(recorded.BlueprintVersionRef, read.BlueprintVersionRef);
        Assert.AreEqual(recorded.ExecutionTargetRef, read.ExecutionTargetRef);
        Assert.AreEqual(recorded.ArtifactRef, read.ArtifactRef);
        Assert.AreEqual(recorded.Outputs, read.Outputs);
        Assert.AreEqual(recorded.InputsJson, read.InputsJson);
        Assert.AreSequenceEqual(["token"], [.. read.SensitiveOutputNames!]);
        var context = Assert.IsInstanceOfType<TerraformContext>(read.ToolContext);
        Assert.AreEqual(TerraformState.Platform, context.State);
        Assert.AreEqual("env/eu/component", context.StateAddress);
        Assert.IsTrue(read.Stands);
    }

    // Why: a slot is one per name in its environment, and the placements in it share the name. A key over every row
    // would refuse the first placement into a slot; one over none would let two instances answer for one slot.
    [TestMethod]
    public async Task ASecondSlotOfOneName_IsRefused_WhileThePlacementsInItShareTheName()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);

        await using var writing = _database.NewContext();
        writing.SlotInstances.Add(new SlotInstance(
            scenario.Environment.ToRef(), scenario.SlotName, scenario.SlotInstance.Desired, scenario.Owner.Id, scenario.Actor.Id));

        // When / Then
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => writing.SaveChangesAsync());
    }
}
