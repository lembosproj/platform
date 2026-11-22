using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// InstanceSpec — the versioned aggregate a <c>WorkloadInstance.Desired</c> resolves from on the developer's side:
/// the declaration of what should run, and the values layered in it.
/// <para>
/// The platform's side is <c>EnvironmentVersion</c>, and it does not choose the blueprint: which blueprint
/// realises a thing is the catalog entry's own <c>BlueprintId</c>.
/// </para>
/// </summary>
[TestClass]
public class IntentAggregateTests
{
    private OrchestratorDatabase _database = null!;

    /// <summary>
    /// Provenance for a spec version, where the test is about something else entirely. A real one
    /// is checked against the component's blueprint when the version is published through a
    /// command; these go straight to the aggregate, which only asks that the reference is a
    /// blueprint version.
    /// </summary>
    private static readonly EntityRef WrittenAgainstSomeBlueprintVersion =
        EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, Guid.CreateVersion7());

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // ── InstanceSpec ──

    // Why: the intent is stored through a hand-written JSON converter, and a converter that loses a
    // field loses it silently — a version would come back wanting Singleton where it declared named
    // slots, and nothing would fail until something was placed in the wrong number of slots.
    [TestMethod]
    public async Task InstanceSpecVersion_RoundTripsItsPlacementIntent()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();

        var component = TestData.Component(owner.Id, actor.Id, system.Id);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();

        var production = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());
        var development = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());
        var spec = new InstanceSpec(
            InstanceSpecType.Component, component.ToRef(), owner.Id, actor.Id);

        spec.PublishNewVersion(
            "1.0.0", WrittenAgainstSomeBlueprintVersion, null, actor.Id, null,
            intent: PlacementIntent.Of(
                new PlacementIntentEntry(
                    production,
                    ["eu-north", "eu-west"],
                    // Two shapes, because each is a separate branch of the rehydrator and a test
                    // covering only literals would pass while references were silently dropped.
                    [
                        InputValue.Literal("logLevel", "\"warn\""),
                        InputValue.FromTemplate("host", "{{ environment.name }}.example.com")
                    ],
                    new Dictionary<string, IReadOnlyList<InputValue>> { ["eu-west"] = [InputValue.Literal("logLevel", "\"debug\"")] },
                    environmentRules: [InputMergeRule.Merge("ports", "name")],
                    slotRules: new Dictionary<string, IReadOnlyList<InputMergeRule>> { ["eu-west"] = [InputMergeRule.Override("logLevel")] }),
                new PlacementIntentEntry(development, ["default"],
                    slotOverrides: new Dictionary<string, IReadOnlyList<InputValue>> { ["default"] = [] }, hasEnvironmentLayer: true)));

        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.InstanceSpecs
            .Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == spec.Id);

        var version = stored.Versions.Single();

        Assert.IsNotNull(version.Intent);
        Assert.HasCount(2, version.Intent.Entries);

        var inProduction = version.Intent.EntryFor(production)!;
        Assert.AreSequenceEqual(["eu-north", "eu-west"], [.. inProduction.SlotNames]);

        Assert.HasCount(2, inProduction.InputOverrides);
        Assert.AreEqual(
            new LiteralExpression("\"warn\""),
            inProduction.InputOverrides.Single(value => value.Name == "logLevel").Expression);
        Assert.AreEqual(
            new TemplateExpression("{{ environment.name }}.example.com"),
            inProduction.InputOverrides.Single(value => value.Name == "host").Expression);

        Assert.AreEqual(new LiteralExpression("\"debug\""), inProduction.OverridesFor("eu-west").Single().Expression);
        Assert.AreEqual(InputMergeRule.Merge("ports", "name"), inProduction.EnvironmentRules.Single());
        Assert.AreEqual(InputMergeRule.Override("logLevel"), inProduction.RulesFor("eu-west").Single());
        Assert.IsEmpty(inProduction.RulesFor("eu-north"));
        Assert.IsEmpty(inProduction.OverridesFor("eu-north"));

        var inDevelopment = version.Intent.EntryFor(development)!;
        Assert.AreSequenceEqual(["default"], [.. inDevelopment.SlotNames]);
        Assert.IsEmpty(inDevelopment.InputOverrides);
        Assert.IsTrue(inDevelopment.HasEnvironmentLayer, "a layer saying nothing is still a layer");
        Assert.IsTrue(inDevelopment.SlotOverrides.ContainsKey("default"));

        Assert.AreEqual(WrittenAgainstSomeBlueprintVersion, version.BlueprintVersionRef);
    }

    // Why: a resource's retention is the guard a decommission path reads, and a mapping that dropped it
    // would default every stored resource to unprotected on the next load.
    [TestMethod]
    public async Task InstanceSpecVersion_RoundTripsAResourceRetentionPolicy()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();

        var resource = TestData.Resource(owner.Id, actor.Id, system.Id);
        _database.Context.Resources.Add(resource);
        await _database.Context.SaveChangesAsync();

        var spec = new InstanceSpec(
            InstanceSpecType.Resource, resource.ToRef(), owner.Id, actor.Id);

        spec.PublishNewVersion(
            "1.0.0", WrittenAgainstSomeBlueprintVersion, null, actor.Id, null,
            retention: new RetentionPolicy(false, TimeSpan.FromDays(7), true));

        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var version = (await reading.InstanceSpecs
                .Include(candidate => candidate.Versions)
                .SingleAsync(candidate => candidate.Id == spec.Id))
            .Versions.Single();

        Assert.IsNotNull(version.Retention);
        Assert.IsFalse(version.Retention.DeletionProtected);
        Assert.AreEqual(TimeSpan.FromDays(7), version.Retention.OrphanGrace);
        Assert.IsTrue(version.Retention.SnapshotBeforeDecommission);
    }

    // Why: input values are a converted collection, and a spec version is the developer's whole
    // declaration — losing one silently changes what gets deployed.
    [TestMethod]
    public async Task InstanceSpecVersion_RoundTripsSuppliedValues()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();
        var component = TestData.Component(owner.Id, actor.Id, system.Id);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();

        var spec = new InstanceSpec(
            InstanceSpecType.Component,
            EntityRef.To(CatalogEntityTypes.Component, component.Id), owner.Id, actor.Id);
        spec.PublishNewVersion(
            "1", WrittenAgainstSomeBlueprintVersion, null, actor.Id,
            [InputValue.Literal("replicas", "3")]);
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.InstanceSpecs
            .Include(candidate => candidate.Versions).ThenInclude(version => version.InputValues)
            .SingleAsync(candidate => candidate.Id == spec.Id);
        var version = stored.Versions.Single();

        Assert.AreEqual(InstanceSpecType.Component, stored.Type);
        Assert.AreEqual(new LiteralExpression("3"), version.FindValue("replicas")!.Expression);
    }

    // Why: a secret is stored as its pointer in three owned columns; one dropped on the way back would hand the module a
    // reference to the wrong secret, or none, and nothing would say so until the workload failed to mount it.
    [TestMethod]
    public async Task InstanceSpecVersion_RoundTripsASecretAsItsPointer()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();
        var component = TestData.Component(owner.Id, actor.Id, system.Id);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();

        var spec = new InstanceSpec(
            InstanceSpecType.Component,
            EntityRef.To(CatalogEntityTypes.Component, component.Id), owner.Id, actor.Id);
        spec.PublishNewVersion(
            "1", WrittenAgainstSomeBlueprintVersion, null, actor.Id,
            [InputValue.FromSecret("database", new SecretReference("secret/{{ environment.name }}/cart", "password", "3"))]);
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.InstanceSpecs
            .Include(candidate => candidate.Versions).ThenInclude(version => version.InputValues)
            .SingleAsync(candidate => candidate.Id == spec.Id);
        var secret = stored.Versions.Single().FindValue("database")!.Expression;

        Assert.AreEqual(
            new SecretExpression(new SecretReference("secret/{{ environment.name }}/cart", "password", "3")), secret);
    }

    // Why: <b>topology is no longer here, and that is the change.</b> A spec is environment-agnostic, so
    // `SelectedSlots(country=DE)` written on one pins a single environment's answer into a declaration
    // meant to hold for all of them. It is a PlacementRule's business now, which is the only place that
    // names both the workload and the environment.
    [TestMethod]
    public async Task InstanceSpecVersion_CarriesNoTopology()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var spec = new InstanceSpec(
            InstanceSpecType.Component,
            EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7()), owner.Id, actor.Id);
        spec.PublishNewVersion("1", WrittenAgainstSomeBlueprintVersion, null, actor.Id);
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        Assert.IsEmpty(
            typeof(InstanceSpecVersion).GetProperties().Where(p => p.Name.Contains("Topology")));
    }

    // Why: a Resource spec gives a resource real declarative intent, instead of it existing only as
    // somebody else's ResourceNeed. This is what the discriminator bought.
    [TestMethod]
    public async Task InstanceSpec_MayDeclareIntentForAResource()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var spec = new InstanceSpec(
            InstanceSpecType.Resource,
            EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()), owner.Id, actor.Id);
        spec.PublishNewVersion(
            "1", WrittenAgainstSomeBlueprintVersion, null, actor.Id,
            [InputValue.Literal("instanceClass", "\"db.t4g.small\"")]);
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.InstanceSpecs
            .Include(candidate => candidate.Versions).ThenInclude(version => version.InputValues)
            .SingleAsync(candidate => candidate.Id == spec.Id);

        Assert.AreEqual(InstanceSpecType.Resource, stored.Type);
        Assert.AreEqual(new LiteralExpression("\"db.t4g.small\""), stored.Versions.Single().FindValue("instanceClass")!.Expression);
    }

    // Why: a spec whose type disagrees with what it references would resolve against the wrong catalog
    // entry entirely — a Component spec pointing at a resource has no blueprint to be written against.
    [TestMethod]
    public void InstanceSpec_WhoseSubjectContradictsItsType_IsRefused()
    {
        var construct = () => new InstanceSpec(
            InstanceSpecType.Component,
            EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()),
            Guid.CreateVersion7(), null);

        Assert.ThrowsExactly<Lembos.Orchestrator.Domain.Exceptions.OrchestratorDomainException>(construct);
    }

    // Why: two specs for one subject would leave an instance with no basis for choosing between them.
    [TestMethod]
    public async Task InstanceSpec_SecondSpecForTheSameComponent_IsRejectedByTheDatabase()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var componentRef = EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());

        _database.Context.InstanceSpecs.Add(
            new InstanceSpec(InstanceSpecType.Component, componentRef, owner.Id, actor.Id));
        await _database.Context.SaveChangesAsync();

        _database.Context.InstanceSpecs.Add(
            new InstanceSpec(InstanceSpecType.Component, componentRef, owner.Id, actor.Id));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _database.Context.SaveChangesAsync());
    }

    [TestMethod]
    public async Task InstanceSpecReadStore_GetForComponent_ProjectsTheEffectiveVersion()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var componentId = Guid.CreateVersion7();
        var spec = new InstanceSpec(
            InstanceSpecType.Component,
            EntityRef.To(CatalogEntityTypes.Component, componentId), owner.Id, actor.Id);
        spec.PublishNewVersion("1", WrittenAgainstSomeBlueprintVersion, null, actor.Id);
        spec.DraftNewVersion("2", WrittenAgainstSomeBlueprintVersion, null, actor.Id);
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new InstanceSpecReadStore(reading);
        var response = await store.GetForComponentAsync(componentId);

        Assert.IsNotNull(response);
        Assert.AreEqual(componentId, response.ComponentId);

        var versions = (await store.GetVersionsForInstanceSpecsAsync([response.Id]))[response.Id].ToList();
        Assert.HasCount(2, versions);
        // A draft is not effective: nothing may resolve from a version still under review.
        Assert.IsTrue(versions.Single(v => v.VersionTag == "1").IsResolvable);
        Assert.IsFalse(versions.Single(v => v.VersionTag == "2").IsResolvable);
    }
}
