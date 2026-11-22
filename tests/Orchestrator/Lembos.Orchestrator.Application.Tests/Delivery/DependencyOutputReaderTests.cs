using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Delivery;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// What a spec's <c>from:</c> reference reads: the outputs of what the subject depends on, where it runs, by the interim
/// binding rule — the dependency in this slot, else in the one slot it stands in, else nowhere.
/// </summary>
[TestClass]
public class DependencyOutputReaderTests
{
    private const string Outputs = """{"endpoint":"checkout-db:5432","secret_ref":"prod/default/checkout-db","password":"hunter2"}""";

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>The scenario's component, now depending on the scenario's resource.</summary>
    private async Task<DeliveryScenario> SeedDependentAsync()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);

        scenario.Component.ReplaceDependencies([CatalogDependency.OnResource(scenario.Resource.Id)], scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        return scenario;
    }

    /// <summary>A completed build of the resource in one slot, publishing <paramref name="outputs"/>.</summary>
    private async Task BuildResourceAsync(DeliveryScenario scenario, string slotName, string outputs = Outputs)
    {
        // Where the resource stands — what tells the rule which slots it occupies — and what stands there.
        var instance = WorkloadInstance.For(
            InstanceType.Resource,
            scenario.Resource.ToRef(),
            EntityRef.To(DeliveryEntityTypes.Environment, scenario.Environment.Id),
            scenario.SlotInstance.Id,
            slotName,
            new DesiredState(
                EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, scenario.BlueprintVersion.Id), null, null, null, null),
            scenario.OwnerId,
            scenario.ActorId);
        instance.RecordDeployment(
            new Deployment(
                EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
                EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, scenario.BlueprintVersion.Id),
                BlueprintToolType.Terraform,
                new TerraformContext(
                    TerraformState.Platform,
                    StateAddressResolver.AddressOf(
                        InstanceType.Resource, scenario.Environment.Id, slotName, scenario.Resource.Id),
                    []),
                null, null, null, null, outputs, ["password"]),
            rollsBack: false,
            scenario.ActorId);
        _database.Context.WorkloadInstances.Add(instance);

        await _database.Context.SaveChangesAsync();
    }

    private static async Task<IReadOnlyDictionary<EntityRef, IReadOnlyDictionary<string, string>>> ReadAsync(
        OrchestratorDbContext context, DeliveryScenario scenario) =>
        await DependencyOutputReader.ForAsync(
            scenario.Component.ToRef(), scenario.Environment.Id, scenario.SlotName,
            new ComponentRepository(context), new ResourceRepository(context),
            new WorkloadInstanceRepository(context), CancellationToken.None);

    // Why: the gap this closes. A spec could write a reference into its database's outputs, validation accepted it,
    // and every placement resolved it to nothing — so a component never received its connection.
    [TestMethod]
    public async Task ASpecReadingItsDatabase_ResolvesThePublishedSecretReference()
    {
        var scenario = await SeedDependentAsync();
        await BuildResourceAsync(scenario, scenario.SlotName);

        var spec = new InstanceSpec(InstanceSpecType.Component, scenario.Component.ToRef(), scenario.OwnerId, scenario.ActorId);
        spec.PublishNewVersion(
            "1.0.0",
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, scenario.BlueprintVersion.Id),
            null, scenario.ActorId,
            [InputValue.From("database", ValueReference.ToDependency(scenario.Resource.ToRef(), "secret_ref"))],
            intent: PlacementIntent.Of(new PlacementIntentEntry(
                EntityRef.To(DeliveryEntityTypes.Environment, scenario.Environment.Id), [scenario.SlotName])));
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var values = await new GetInstanceSpecVersionValuesQueryHandler(
                new InstanceSpecRepository(reading), new ComponentRepository(reading), new ResourceRepository(reading),
                new EnvironmentRepository(reading), new EnvironmentInstanceRepository(reading),
                new ExecutionTargetRepository(reading), new BlueprintRepository(reading),
                new WorkloadInstanceRepository(reading))
            .Handle(
                new GetInstanceSpecVersionValuesQuery(spec.Id, spec.Versions.Single().Id, scenario.Environment.Id, scenario.SlotName),
                CancellationToken.None);

        Assert.IsNotNull(values);
        Assert.Contains("\"database\":\"prod/default/checkout-db\"", values.InputsJson);
    }

    // Why: a reference copies what it reads into the consumer's recorded inputs, so a value its tool marked sensitive
    // would leave the dependency and sit in plain sight on another workload.
    [TestMethod]
    public async Task ASensitiveOutput_IsNotReadable()
    {
        var scenario = await SeedDependentAsync();
        await BuildResourceAsync(scenario, scenario.SlotName);

        await using var reading = _database.NewContext();
        var outputs = (await ReadAsync(reading, scenario))[scenario.Resource.ToRef()];

        Assert.AreEqual("\"checkout-db:5432\"", outputs["endpoint"]);
        Assert.IsFalse(outputs.ContainsKey("password"));
    }

    // Why: a singleton database beside a component in several slots is the ordinary shape — every slot reads the one.
    [TestMethod]
    public async Task ADependencyInOneOtherSlot_IsReadFromThere()
    {
        var scenario = await SeedDependentAsync();
        await BuildResourceAsync(scenario, "eu-north");

        await using var reading = _database.NewContext();
        var outputs = await ReadAsync(reading, scenario);

        Assert.AreEqual("\"prod/default/checkout-db\"", outputs[scenario.Resource.ToRef()]["secret_ref"]);
    }

    // Why: standing in two slots and not this one, either would be a guess — and a wrong guess points a workload at
    // another market's data. Unresolved is the honest answer until a binding is declared.
    [TestMethod]
    public async Task ADependencyInSeveralOtherSlots_IsReadNowhere()
    {
        var scenario = await SeedDependentAsync();
        await BuildResourceAsync(scenario, "eu-north");
        await BuildResourceAsync(scenario, "eu-south");

        await using var reading = _database.NewContext();
        var outputs = await ReadAsync(reading, scenario);

        Assert.IsFalse(outputs.ContainsKey(scenario.Resource.ToRef()));
    }

    // Why: only declared edges are read. A component naming no dependency must not see outputs of something it never
    // said it uses, even where that thing stands beside it.
    [TestMethod]
    public async Task AnUndeclaredDependency_IsNotRead()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        await BuildResourceAsync(scenario, scenario.SlotName);

        await using var reading = _database.NewContext();
        var outputs = await ReadAsync(reading, scenario);

        Assert.IsEmpty(outputs);
    }
}
