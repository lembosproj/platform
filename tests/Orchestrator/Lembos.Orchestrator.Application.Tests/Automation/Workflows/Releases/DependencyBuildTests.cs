using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Delivery;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Microsoft.EntityFrameworkCore;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows.Releases;

/// <summary>
/// A release waits at a destination for what its version reads to be built there (ADR015): checkout-cache reads
/// checkout-db's outputs, so its release waits for checkout-db, and the end of checkout-db's work lets it go on.
/// </summary>
/// <remarks>Each request is committed on its own, as the pipeline commits it.</remarks>
[TestClass]
public class DependencyBuildTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>The scenario, with checkout-cache depending on its resource, checkout-db, and a spec for each.</summary>
    private async Task<(DeliveryScenario Scenario, Resource Cache)> SeedAsync()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        // The triggers act as the platform, which places what they enter as its author.
        _database.Context.Principals.Add(ServiceAccount.CreatePlatform(PlatformPrincipal.Id, PlatformPrincipal.Name));
        _database.Context.PlacementRules.Add(TestData.PlacementRule(
            scenario.OwnerId, scenario.ActorId, "floor", environment: EnvironmentSelector.Any));

        var cache = TestData.Resource(scenario.OwnerId, scenario.ActorId, scenario.System.Id, "checkout-cache");
        cache.ReplaceDependencies([CatalogDependency.OnResource(scenario.Resource.Id)], scenario.ActorId);
        _database.Context.Resources.Add(cache);

        _database.Context.InstanceSpecs.Add(
            new InstanceSpec(InstanceSpecType.Resource, scenario.Resource.ToRef(), scenario.OwnerId, scenario.ActorId));
        _database.Context.InstanceSpecs.Add(new InstanceSpec(InstanceSpecType.Resource, cache.ToRef(), scenario.OwnerId, scenario.ActorId));
        await _database.Context.SaveChangesAsync();

        return (scenario, cache);
    }

    /// <summary>Publishes a version of <paramref name="subjectId"/>'s spec placing it in the scenario's slot.</summary>
    private async Task<Guid> PublishAsync(
        DeliveryScenario scenario, Guid subjectId, string tag, IEnumerable<InputValue>? values = null)
    {
        await using var writing = _database.NewContext();

        var spec = (await new InstanceSpecRepository(writing).GetBySubjectIdAsync(subjectId))!;
        var version = spec.PublishNewVersion(
            tag, scenario.BlueprintVersionRef(), null, scenario.ActorId, values,
            PlacementIntent.Of(new PlacementIntentEntry(scenario.Environment.ToRef(), [scenario.SlotName])));

        await writing.SaveChangesAsync();
        return version.Id;
    }

    /// <summary>A version of checkout-cache that reads checkout-db's url.</summary>
    private Task<Guid> PublishReadingAsync(DeliveryScenario scenario, Resource cache) =>
        PublishAsync(
            scenario, cache.Id, "1.0.0", [InputValue.From("db_url", ValueReference.ToDependency(scenario.Resource.ToRef(), "url"))]);

    private async Task<Guid> ReleaseAsync(Guid subjectId, Guid versionId)
    {
        await using var writing = _database.NewContext();

        var id = await WorkflowFixtures.ResourceReleaseMaker(writing).Handle(
            new ReleaseResourceVersionCommand(subjectId, versionId), CancellationToken.None);

        await writing.SaveChangesAsync();
        return id;
    }

    private async Task PassAsync(Guid subjectId)
    {
        await using var writing = _database.NewContext();

        await WorkflowFixtures.ReleaseDestinationsPasser(writing).Handle(
            new PassReleaseDestinationsCommand(CatalogEntityTypes.Resource, subjectId), CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private async Task AbandonAsync(DeliveryScenario scenario, Guid releaseId)
    {
        await using var writing = _database.NewContext();

        await new AbandonReleaseCommandHandler(
                new WorkflowRepository(writing), new GroupExecutionRepository(writing), DeliveryScenario.Subjects(writing),
                new TestPrincipal(scenario.ActorId), new TestOwnershipGuard())
            .Handle(new AbandonReleaseCommand(releaseId, "Not now."), CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    /// <summary>A slot of the scenario's environment beside its default one.</summary>
    private async Task<SlotInstance> SlotAsync(DeliveryScenario scenario, string name)
    {
        var slot = new SlotInstance(
            scenario.Environment.ToRef(), name, EnvironmentDesiredState.For(scenario.EnvironmentVersion, new SlotDefinition(name, null)),
            scenario.OwnerId, scenario.ActorId);

        _database.Context.SlotInstances.Add(slot);
        await _database.Context.SaveChangesAsync();
        return slot;
    }

    /// <summary>checkout-db placed in a slot of the scenario's environment, built and publishing its url unless told not.</summary>
    private async Task<WorkloadInstance> PlacedAsync(DeliveryScenario scenario, SlotInstance? slot = null, bool built = true)
    {
        var placement = WorkloadInstance.For(
            InstanceType.Resource, scenario.Resource.ToRef(), scenario.Environment.ToRef(),
            slot?.Id ?? scenario.SlotInstance.Id, slot?.SlotName ?? scenario.SlotName,
            new DesiredState(scenario.BlueprintVersionRef(), null, null, null, null), scenario.OwnerId, scenario.ActorId);

        if (built)
        {
            placement.RecordDeployment(
                new Deployment(
                    EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
                    scenario.BlueprintVersionRef(), BlueprintToolType.Terraform,
                    new TerraformContext(TerraformState.Platform, "prod/default/checkout-db", []), scenario.ExecutionTarget.ToRef(),
                    null, null, null, """{"url":"postgres://checkout-db"}""", []),
                rollsBack: false, scenario.ActorId);
        }

        _database.Context.WorkloadInstances.Add(placement);
        await _database.Context.SaveChangesAsync();
        return placement;
    }

    private async Task<GroupExecution> GroupAsync(Guid workflowId, string key) =>
        await VersionProvisions.GroupAsync(_database, workflowId, key);

    private static string Entering(DeliveryScenario scenario) =>
        DestinationStepGroup.EnteringKeyOf(IntentReleasePath.KeyOf(scenario.Environment));

    private static string Deploying(DeliveryScenario scenario) =>
        ReleaseStepGroup.KeyAt(IntentReleasePath.KeyOf(scenario.Environment), scenario.SlotName);

    // ── Waiting for it ──

    // Why: a release entered before what it reads is built deploys with nothing to read, and never picks the outputs up.
    // Nothing will build it here on its own, so the reason says what to do, and the owners are told once.
    [TestMethod]
    public async Task AReleaseReadingADependencyNothingHasBuilt_WaitsAtItsDestination_AndSaysWhatToDo()
    {
        // Given
        var (scenario, cache) = await SeedAsync();
        var id = await ReleaseAsync(cache.Id, await PublishReadingAsync(scenario, cache));

        // When
        await PassAsync(cache.Id);
        await PassAsync(cache.Id);

        // Then
        var entering = await GroupAsync(id, Entering(scenario));
        var destination = entering.FindStep(Keys.Destination)!;
        Assert.AreEqual(StepStatus.Waiting, destination.Status);
        Assert.Contains("nothing has built it there yet", destination.Reason!);
        Assert.Contains($"Release {scenario.Resource.Name} there", destination.Reason!);
        Assert.AreEqual(scenario.Resource.ToRef(), entering.AwaitsDependency);
        Assert.IsFalse((await GroupAsync(id, Deploying(scenario))).IsReached);

        await using var reading = _database.NewContext();
        Assert.AreEqual(1, await reading.AuditLog.CountAsync(log => log.EventName == "destination-awaits-dependency"));

        // The API names what it waits for, as the reason does, so a page links it there.
        var read = await DeliveryScenario.Details(reading).ReadAsync((await new WorkflowRepository(reading).GetAsync(id))!, null, default);
        var awaited = read!.Executions.Single(execution => execution.GroupKey == Entering(scenario)).AwaitsDependency;
        Assert.AreEqual(new AwaitedDependencyDto(CatalogEntityTypes.Resource, scenario.Resource.Id, scenario.Resource.Name.ToString()), awaited);
        Assert.Contains(awaited!.Name, destination.Reason!);
    }

    // Why: what the release reads stands, so nothing holds it; waiting would only delay it.
    [TestMethod]
    public async Task AReleaseReadingADependencyThatStands_EntersItsDestination()
    {
        // Given
        var (scenario, cache) = await SeedAsync();
        await PlacedAsync(scenario);
        var id = await ReleaseAsync(cache.Id, await PublishReadingAsync(scenario, cache));

        // When
        await PassAsync(cache.Id);

        // Then
        var entering = await GroupAsync(id, Entering(scenario));
        Assert.AreEqual(StepStatus.Succeeded, entering.FindStep(Keys.Destination)!.Status);
        Assert.IsNull(entering.AwaitsDependency);
        Assert.IsTrue((await GroupAsync(id, Deploying(scenario))).IsReached);
    }

    // Why: work on the dependency made before the release changes what it reads; entering first would deploy with the
    // outputs that work is about to replace.
    [TestMethod]
    public async Task WorkOnTheDependencyMadeBeforeTheRelease_HoldsIt_UntilThatWorkEnds()
    {
        // Given
        var (scenario, cache) = await SeedAsync();
        await PlacedAsync(scenario);
        var building = await ReleaseAsync(scenario.Resource.Id, await PublishAsync(scenario, scenario.Resource.Id, "2.0.0"));
        var id = await ReleaseAsync(cache.Id, await PublishReadingAsync(scenario, cache));

        // When
        await PassAsync(cache.Id);

        // Then
        var destination = (await GroupAsync(id, Entering(scenario))).FindStep(Keys.Destination)!;
        Assert.AreEqual(StepStatus.Waiting, destination.Status);
        Assert.Contains("has not finished there", destination.Reason!);

        // When
        await AbandonAsync(scenario, building);
        await PassAsync(scenario.Resource.Id);

        // Then
        Assert.IsTrue((await GroupAsync(id, Deploying(scenario))).IsReached);
    }

    // Why: work made after the release never holds it, so two releases can never wait on each other.
    [TestMethod]
    public async Task WorkOnTheDependencyMadeAfterTheRelease_DoesNotHoldIt()
    {
        // Given
        var (scenario, cache) = await SeedAsync();
        await PlacedAsync(scenario);
        var id = await ReleaseAsync(cache.Id, await PublishReadingAsync(scenario, cache));
        await ReleaseAsync(scenario.Resource.Id, await PublishAsync(scenario, scenario.Resource.Id, "2.0.0"));

        // When
        await PassAsync(cache.Id);

        // Then
        Assert.IsTrue((await GroupAsync(id, Deploying(scenario))).IsReached);
    }

    // Why: the end of the dependency's work is what lets a destination waiting for it go on; nothing else passes a
    // release of another subject.
    [TestMethod]
    public async Task ADestinationWaitingForADependency_IsPassedWithTheDependency()
    {
        // Given
        var (scenario, cache) = await SeedAsync();
        var id = await ReleaseAsync(cache.Id, await PublishReadingAsync(scenario, cache));
        await PassAsync(cache.Id);
        await PlacedAsync(scenario);

        // When
        await PassAsync(scenario.Resource.Id);

        // Then
        var entering = await GroupAsync(id, Entering(scenario));
        Assert.AreEqual(StepStatus.Succeeded, entering.FindStep(Keys.Destination)!.Status);
        Assert.IsNull(entering.AwaitsDependency);
        Assert.IsTrue((await GroupAsync(id, Deploying(scenario))).IsReached);
    }

    // ── Which instance it reads ──

    // Why: placed in several other slots, the dependency binds to none of them, so waiting would never end. The
    // destination fails, saying where it is placed, and a person retries once the placements are fixed.
    [TestMethod]
    public async Task ADependencyPlacedInSeveralOtherSlots_FailsTheDestination_SayingWhereItIs()
    {
        // Given
        var (scenario, cache) = await SeedAsync();
        await PlacedAsync(scenario, await SlotAsync(scenario, "eu"));
        await PlacedAsync(scenario, await SlotAsync(scenario, "us"));
        var id = await ReleaseAsync(cache.Id, await PublishReadingAsync(scenario, cache));

        // When
        await PassAsync(cache.Id);

        // Then
        var destination = (await GroupAsync(id, Entering(scenario))).FindStep(Keys.Destination)!;
        Assert.AreEqual(StepStatus.Failed, destination.Status);
        Assert.Contains("slots 'eu', 'us'", destination.Error ?? destination.Reason!);
    }

    // Why: one instance of the dependency for each of the consumer's slots, or one shared by all of them — the same
    // slot is read where it is placed there, else its one slot in the environment, and a torn-down one is not placed.
    [TestMethod]
    public async Task ADependency_IsReadInTheConsumersSlot_ElseInItsOneSlotInTheEnvironment()
    {
        // Given
        var (scenario, _) = await SeedAsync();
        var eu = await SlotAsync(scenario, "eu");
        var shared = await PlacedAsync(scenario, eu);

        // When
        var bound = await BindingAsync(scenario, scenario.SlotName);

        // Then
        Assert.AreEqual(shared.Id, bound.Instance!.Id);

        // When
        var own = await PlacedAsync(scenario);
        var oneToOne = await BindingAsync(scenario, scenario.SlotName);

        // Then
        Assert.AreEqual(own.Id, oneToOne.Instance!.Id);
        Assert.IsTrue((await BindingAsync(scenario, "us")).IsAmbiguous);
    }

    private async Task<DependencyBinding> BindingAsync(DeliveryScenario scenario, string slotName)
    {
        await using var reading = _database.NewContext();

        return await DependencyBindingResolver.ForAsync(
            scenario.Resource.ToRef(), scenario.Environment.Id, slotName, new WorkloadInstanceRepository(reading), CancellationToken.None);
    }
}
