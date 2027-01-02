using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// What a version leaves: said on the draft, drawn on the release, and taken away by the release as it advances —
/// by a teardown group of its own, only as a resource's retention allows (ADR005).
/// </summary>
[TestClass]
public class ReleaseDepartureTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>A second environment, staging, standing in its one slot on the scenario's target, so a version can move there.</summary>
    private async Task<DeliveryEnvironment> AddStagingAsync(DeliveryScenario scenario)
    {
        var staging = new DeliveryEnvironment(
            QualifiedName.Default("staging"), EnvironmentType.Shared, EnvironmentStage.Staging,
            scenario.OwnerId, null, scenario.ActorId);
        var version = staging.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(scenario.ExecutionTarget.ToRef()), null, false, null, null, null, "seeded", scenario.ActorId);
        _database.Context.Environments.Add(staging);

        await RealiseAsync(scenario, staging, version, SlotDefinition.DefaultSlotName);
        return staging;
    }

    /// <summary>A slot standing: realised, bound to the scenario's target and observed built, so a rollout can land.</summary>
    private async Task RealiseAsync(DeliveryScenario scenario, DeliveryEnvironment environment, EnvironmentVersion version, string slotName)
    {
        var desired = EnvironmentDesiredState.For(version, version.FindSlot(slotName)!);
        var instance = new SlotInstance(environment.ToRef(), slotName, desired, scenario.OwnerId, scenario.ActorId);
        instance.BindTargets(Hosting.On(scenario.ExecutionTarget.ToRef()), scenario.ActorId);
        instance.RecordObservedState(
            new EnvironmentObservedState(
                desired.EnvironmentVersionRef, desired.Signature,
                desired.BlueprintVersionRef, null, HealthStatus.Healthy, "seeded"),
            DateTimeOffset.UtcNow, scenario.ActorId);

        _database.Context.SlotInstances.Add(instance);
        await _database.Context.SaveChangesAsync();
    }

    // Why: what a version leaves is a decision its author is making, so the draft says it before it is published, in
    // the words the release will act on — a caution, since leaving is allowed.
    [TestMethod]
    public async Task ADraftThatLeavesAPlace_SaysSoAsACaution()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var staging = await AddStagingAsync(scenario);

        var spec = new InstanceSpec(
            InstanceSpecType.Component, scenario.Component.ToRef(), scenario.OwnerId, scenario.ActorId);
        var draft = spec.DraftNewVersion(
            "1.1.0", scenario.BlueprintVersionRef(), null, scenario.ActorId,
            intent: PlacementIntent.Of(new PlacementIntentEntry(staging.ToRef(), [SlotDefinition.DefaultSlotName])));
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var validator = new InstanceSpecInputValidator(
            new ComponentRepository(reading), new ResourceRepository(reading), new SoftwareSystemRepository(reading),
            new BlueprintRepository(reading), new InstanceSpecRepository(reading), new EnvironmentRepository(reading),
            new EnvironmentInstanceRepository(reading),
            new PlacementRuleRepository(reading));
        var readiness = (await new GetInstanceSpecVersionReadinessQueryHandler(
                new InstanceSpecRepository(reading), validator, new WorkloadInstanceRepository(reading),
                new EnvironmentRepository(reading), new EnvironmentInstanceRepository(reading), new ComponentRepository(reading),
                new StateFileRepository(reading))
            .Handle(new GetInstanceSpecVersionReadinessQuery(spec.Id, draft.Id), CancellationToken.None))!;

        var placement = readiness.Single(section => section.Section == InstanceSpecSections.DestinationsAndReleasePath);
        Assert.AreEqual(ReadinessStatus.Caution, placement.Status);
        Assert.Contains($"Leaves {scenario.Environment.Name} · {scenario.SlotName}", placement.Note);
        Assert.Contains("as the release starts", placement.Note);
    }
    // Why: a release whose path reached an environment with nothing built deployed the stages before it, then failed its
    // stage there and read as failed as a whole. Known before publishing, so the draft says it.
    [TestMethod]
    public async Task ADraftThatPlacesInASlotNothingHasBuilt_SaysSoAsACaution()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var prod = new DeliveryEnvironment(
            QualifiedName.Default("unbuilt-prod"), EnvironmentType.Shared, EnvironmentStage.Production,
            scenario.OwnerId, null, scenario.ActorId);
        var version = prod.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(scenario.ExecutionTarget.ToRef()), null, false, null, null, null, "seeded", scenario.ActorId);
        _database.Context.Environments.Add(prod);
        var desired = EnvironmentDesiredState.For(version, version.FindSlot(SlotDefinition.DefaultSlotName)!);
        _database.Context.SlotInstances.Add(
            new SlotInstance(prod.ToRef(), SlotDefinition.DefaultSlotName, desired, scenario.OwnerId, scenario.ActorId));

        var spec = new InstanceSpec(
            InstanceSpecType.Component, scenario.Component.ToRef(), scenario.OwnerId, scenario.ActorId);
        var draft = spec.DraftNewVersion(
            "1.1.0", scenario.BlueprintVersionRef(), null, scenario.ActorId,
            intent: PlacementIntent.Of(
                new PlacementIntentEntry(scenario.Environment.ToRef(), [scenario.SlotName]),
                new PlacementIntentEntry(prod.ToRef(), [SlotDefinition.DefaultSlotName])));
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var validator = new InstanceSpecInputValidator(
            new ComponentRepository(reading), new ResourceRepository(reading), new SoftwareSystemRepository(reading),
            new BlueprintRepository(reading), new InstanceSpecRepository(reading), new EnvironmentRepository(reading),
            new EnvironmentInstanceRepository(reading),
            new PlacementRuleRepository(reading));
        var readiness = (await new GetInstanceSpecVersionReadinessQueryHandler(
                new InstanceSpecRepository(reading), validator, new WorkloadInstanceRepository(reading),
                new EnvironmentRepository(reading), new EnvironmentInstanceRepository(reading), new ComponentRepository(reading),
                new StateFileRepository(reading))
            .Handle(new GetInstanceSpecVersionReadinessQuery(spec.Id, draft.Id), CancellationToken.None))!;

        var placement = readiness.Single(section => section.Section == InstanceSpecSections.DestinationsAndReleasePath);
        Assert.AreEqual(ReadinessStatus.Caution, placement.Status);
        Assert.Contains($"Slot '{SlotDefinition.DefaultSlotName}' of {prod.Name} is not built yet", placement.Note);
        Assert.DoesNotContain($"of {scenario.Environment.Name} is not built", placement.Note);
    }

    // Why: the page offers to leave such an environment out of the draft, so it needs which one, not only the sentence.
    [TestMethod]
    public async Task ADraftsUnbuiltPlacements_NameEachEnvironmentAndItsSlots()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var prod = new DeliveryEnvironment(
            QualifiedName.Default("unbuilt-prod"), EnvironmentType.Shared, EnvironmentStage.Production,
            scenario.OwnerId, null, scenario.ActorId);
        var version = prod.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(scenario.ExecutionTarget.ToRef()), null, false, null, null, null, "seeded", scenario.ActorId);
        _database.Context.Environments.Add(prod);
        _database.Context.SlotInstances.Add(new SlotInstance(
            prod.ToRef(), SlotDefinition.DefaultSlotName,
            EnvironmentDesiredState.For(version, version.FindSlot(SlotDefinition.DefaultSlotName)!), scenario.OwnerId, scenario.ActorId));
        var spec = new InstanceSpec(InstanceSpecType.Component, scenario.Component.ToRef(), scenario.OwnerId, scenario.ActorId);
        var draft = spec.DraftNewVersion(
            "1.1.0", scenario.BlueprintVersionRef(), null, scenario.ActorId,
            intent: PlacementIntent.Of(
                new PlacementIntentEntry(scenario.Environment.ToRef(), [scenario.SlotName]),
                new PlacementIntentEntry(prod.ToRef(), [SlotDefinition.DefaultSlotName])));
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var unbuilt = await new GetInstanceSpecVersionUnbuiltQueryHandler(
                new InstanceSpecRepository(reading), new EnvironmentRepository(reading), new EnvironmentInstanceRepository(reading))
            .Handle(new GetInstanceSpecVersionUnbuiltQuery(spec.Id, draft.Id), CancellationToken.None);

        var place = unbuilt.Single();
        Assert.AreEqual(prod.Id, place.EnvironmentId);
        Assert.AreSequenceEqual([SlotDefinition.DefaultSlotName], [.. place.SlotNames]);
    }
}
