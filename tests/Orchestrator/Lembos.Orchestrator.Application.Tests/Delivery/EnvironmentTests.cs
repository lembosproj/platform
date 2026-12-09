using GreenDonut.Data;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Microsoft.EntityFrameworkCore;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// The environment layer's persistence, now split across the two aggregates the four-phase model asks for:
/// <see cref="DeliveryEnvironment"/> holding identity plus immutable versions that <i>declare</i> slots, and
/// <see cref="EnvironmentInstance"/> holding one <i>realisation</i> per declared slot.
/// <para>
/// The root names no system it is "for". A single link cannot say "these three domains" or "everything except
/// payments", so which workloads an environment admits is a <c>PlacementRule</c> question — which is also what
/// stops a team appearing to own a cluster the platform has to supply.
/// </para>
/// </summary>
[TestClass]
public class EnvironmentTests
{
    /// <summary>One page that holds every row these tests make.</summary>
    private static readonly PagingArguments Everything = new(50);

    private OrchestratorDatabase _database = null!;

    /// <summary>
    /// A fresh requirement per call. It maps as an owned entity, so handing the same instance to two
    /// versions would have EF track one object under two owners.
    /// </summary>
    /// <summary>
    /// The account these environments run against. Named rather than matched: a version says where
    /// it runs, and publishing checks that target rather than searching for one.
    /// </summary>
    private static readonly EntityRef ATarget =
        EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private static DeliveryEnvironment NewEnvironment(
        Guid ownerId,
        Guid actorId,
        string name = "prod",
        EnvironmentType type = EnvironmentType.Shared,
        EnvironmentStage? stage = null) =>
        new(QualifiedName.Default(name), type, stage ?? EnvironmentStage.Production, ownerId,
            "seeded", actorId);

    private static readonly EntityRef AnotherTarget =
        EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    /// <summary>An observation that everything <paramref name="desired"/> asks for has been built.</summary>
    private static EnvironmentObservedState Built(EnvironmentDesiredState desired) =>
        new(desired.EnvironmentVersionRef, desired.Signature,
            desired.BlueprintVersionRef, desired.InputsJson,
            HealthStatus.Healthy, "reconciler");

    private static SlotInstance Realise(
        DeliveryEnvironment environment,
        EnvironmentVersion version,
        string slotName,
        Guid ownerId,
        Guid actorId,
        Guid? targetId = null)
    {
        var desired = EnvironmentDesiredState.For(
            version, version.FindSlot(slotName) ?? new SlotDefinition(slotName, null));

        var instance = new SlotInstance(
            environment.ToRef(), slotName, desired, ownerId, actorId);

        if (targetId is { } id)
            instance.BindTargets(Hosting.On(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, id)), actorId);

        return instance;
    }

    // ── The root ──

    // Why: Stage is a closed set stored as its value, and the version collection is the root's only
    // decidable content. Both are separate mapping strategies on one aggregate.
    [TestMethod]
    public async Task Environment_RoundTripsStageAndItsVersions()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = NewEnvironment(owner.Id, actor.Id, type: EnvironmentType.Dedicated);
        environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
            [new SlotDefinition("de", [SlotDimension.Of("country", "DE")])],
            [new EnvironmentOutput("ingressDomain", "\"de.example.com\"")],
            null, "seeded", actor.Id);

        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await new EnvironmentRepository(reading).GetAsync(environment.Id);

        Assert.IsNotNull(stored);
        Assert.AreEqual(EnvironmentStage.Production, stored.Stage);
        Assert.AreEqual(EnvironmentType.Dedicated, stored.Type);
        Assert.AreEqual(EnvironmentStatus.Active, stored.Status);

        var version = stored.EffectiveVersion;
        Assert.IsNotNull(version);
        Assert.AreEqual("de", version.Slots.Single().Name);
        Assert.AreEqual("DE", version.Slots.Single().Dimensions.Single().Value);
        Assert.AreEqual("\"de.example.com\"", version.FindOutput("ingressDomain")!.Json);
    }

    // Why: a version naming a blueprint version is the caller the Environment blueprint type was added for.
    // The pin has to survive persistence, or "why is this cluster shaped like that" loses its answer —
    // and so does the target it names, which is now a decision rather than the result of a search.
    [TestMethod]
    public async Task EnvironmentVersion_RoundTripsItsBlueprintVersionPinAndNamedTarget()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprintVersionId = Guid.CreateVersion7();
        var targetId = Guid.CreateVersion7();

        var environment = NewEnvironment(owner.Id, actor.Id);
        environment.PublishNewVersion(
            "1.0.0",
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersionId),
            Hosting.On(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, targetId)),
            ["hardened-runtime", "gpu"],
            false,
            null, null, null, "seeded", actor.Id);

        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await new EnvironmentRepository(reading).GetAsync(environment.Id);
        var version = stored!.EffectiveVersion!;

        Assert.AreEqual(blueprintVersionId, version.BlueprintVersionRef.Id);
        Assert.AreEqual(targetId, version.Targets.Single().TargetRef.Id);
        Assert.IsFalse(version.AllowsCrossTargetSlots);
        Assert.AreSequenceEqual(
            ["hardened-runtime", "gpu"], [.. version.RequiredCapabilities]);
    }

    [TestMethod]
    public async Task Environment_DuplicateQualifiedName_IsRejectedByTheDatabase()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.Environments.Add(NewEnvironment(owner.Id, actor.Id, "prod"));
        await _database.Context.SaveChangesAsync();

        _database.Context.Environments.Add(NewEnvironment(owner.Id, actor.Id, "prod"));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _database.Context.SaveChangesAsync());
    }

    // Why: a version declaring no slots means "not subdivided", so it gets the implicit single slot.
    // Every reader keys uniformly on a slot name and none has to special-case an empty set.
    [TestMethod]
    public async Task EnvironmentVersion_DeclaringNoSlots_PersistsTheImplicitDefault()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = NewEnvironment(owner.Id, actor.Id);
        environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false, null, null, null, "seeded", actor.Id);

        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await new EnvironmentRepository(reading).GetAsync(environment.Id);

        Assert.AreEqual(SlotDefinition.DefaultSlotName, stored!.Slots.Single().Name);
    }

    // Why: <b>changing the slot set is now a versioned act.</b> Publishing v2 leaves v1 intact, so an
    // instance that pins v1 still resolves — and the difference between the two sets is exactly what says
    // which slots need realising and which need draining.
    [TestMethod]
    public async Task PublishingASecondVersion_LeavesTheFirstResolvable()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = NewEnvironment(owner.Id, actor.Id);
        var first = environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
            [new SlotDefinition("de", [SlotDimension.Of("country", "DE")])],
            null, null, "seeded", actor.Id);
        var second = environment.PublishNewVersion(
            "2.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
            [
                new SlotDefinition("de", [SlotDimension.Of("country", "DE")]),
                new SlotDefinition("se", [SlotDimension.Of("country", "SE")])
            ],
            null, null, "added se", actor.Id);

        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await new EnvironmentRepository(reading).GetAsync(environment.Id);

        Assert.AreEqual(second.Id, stored!.EffectiveVersion!.Id);
        Assert.HasCount(2, stored.Slots);
        Assert.HasCount(1, stored.FindVersion(first.Id)!.Slots);
    }

    // Why: two environments may both offer a slot called "de". A slot name is only unique within its
    // environment, which is why the realisation and not the name is what everything downstream keys on.
    [TestMethod]
    public async Task TwoEnvironments_MayEachDeclareASlotOfTheSameName()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);

        foreach (var name in new[] { "prod", "staging" })
        {
            var environment = NewEnvironment(owner.Id, actor.Id, name);
            var version = environment.PublishNewVersion(
                "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
                [new SlotDefinition("de", [SlotDimension.Of("country", "DE")])],
                null, null, "seeded", actor.Id);

            _database.Context.Environments.Add(environment);
            _database.Context.SlotInstances.Add(
                Realise(environment, version, "de", owner.Id, actor.Id));
        }

        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        Assert.HasCount(2, await reading.SlotInstances.ToListAsync());
    }

    // ── Realisations ──

    // Why: the binding is the fact that makes placement deterministic. Losing it on a round trip would put
    // the physical target back to being re-derived, which is the defect the redesign removed.
    [TestMethod]
    public async Task EnvironmentInstance_RoundTripsItsBindingPinsAndOutputs()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var target = TestData.ExecutionTarget(owner.Id, actor.Id);
        _database.Context.ExecutionTargets.Add(target);

        var environment = NewEnvironment(owner.Id, actor.Id);
        var version = environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
            [new SlotDefinition("de", [SlotDimension.Of("country", "DE")])],
            null, null, "seeded", actor.Id);
        _database.Context.Environments.Add(environment);

        var instance = Realise(environment, version, "de", owner.Id, actor.Id, target.Id);
        instance.RecordRealizationOutputs(
            [
                new EnvironmentOutput("vpcId", "\"vpc-123\""),
                new EnvironmentOutput("subnetIds", """["subnet-a","subnet-b"]""")
            ], actor.Id);
        _database.Context.SlotInstances.Add(instance);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await new EnvironmentInstanceRepository(reading).GetAsync(instance.Id);

        Assert.IsNotNull(stored);
        Assert.AreEqual("de", stored.SlotName);
        Assert.AreEqual(environment.Id, stored.EnvironmentRef.Id);
        Assert.IsTrue(stored.IsBoundTo(target.ToRef()));
        Assert.IsNotNull(stored.TargetBoundAt);
        Assert.AreEqual(version.Id, stored.Desired.EnvironmentVersionRef.Id);
        Assert.AreEqual("\"vpc-123\"", stored.FindRealizationOutput("vpcId")!.Json);
        Assert.HasCount(2, stored.RealizationOutputs);
    }

    // Why: the key that survives a republish. If the lookup were by id, v2 would create a second instance
    // for a slot that already exists rather than finding the one already running.
    [TestMethod]
    public async Task EnvironmentInstanceRepository_GetForSlot_FindsItByName()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = NewEnvironment(owner.Id, actor.Id);
        var version = environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
            [
                new SlotDefinition("de", [SlotDimension.Of("country", "DE")]),
                new SlotDefinition("se", [SlotDimension.Of("country", "SE")])
            ],
            null, null, "seeded", actor.Id);
        _database.Context.Environments.Add(environment);
        _database.Context.SlotInstances.AddRange(
            Realise(environment, version, "de", owner.Id, actor.Id),
            Realise(environment, version, "se", owner.Id, actor.Id));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new EnvironmentInstanceRepository(reading);

        Assert.AreEqual("se", (await repository.GetForSlotAsync(environment.Id, "se"))!.SlotName);
        Assert.IsNull(await repository.GetForSlotAsync(environment.Id, "sg"));
        Assert.HasCount(2, await repository.GetForEnvironmentAsync(environment.Id));
    }

    // Why: draining a target means finding everything bound to it. Without this the transition designed
    // for in ADR005 has no work list to walk.
    [TestMethod]
    public async Task EnvironmentInstanceRepository_GetBoundToTarget_FindsTheDrainList()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var retiring = TestData.ExecutionTarget(owner.Id, actor.Id, "eu-west-1-old");
        var replacement = TestData.ExecutionTarget(owner.Id, actor.Id, "eu-west-1-new");
        _database.Context.ExecutionTargets.AddRange(retiring, replacement);

        var environment = NewEnvironment(owner.Id, actor.Id);
        var version = environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
            [
                new SlotDefinition("de", [SlotDimension.Of("country", "DE")]),
                new SlotDefinition("se", [SlotDimension.Of("country", "SE")])
            ],
            null, null, "seeded", actor.Id);
        _database.Context.Environments.Add(environment);
        _database.Context.SlotInstances.AddRange(
            Realise(environment, version, "de", owner.Id, actor.Id, retiring.Id),
            Realise(environment, version, "se", owner.Id, actor.Id, replacement.Id));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var bound = await new EnvironmentInstanceRepository(reading).GetBoundToTargetAsync(retiring.Id);

        Assert.AreEqual("de", bound.Single().SlotName);
    }

    // Why: out of date is the reconciler's queue, and it has to be answerable from storage rather than by loading every
    // instance and computing. A landing zone out of date is the foundation's alone: every slot out of date with it
    // made one fact N, and sent a reconciler to every slot to rebuild the one thing they share.
    [TestMethod]
    public async Task EnvironmentInstanceRepository_GetOutOfDate_FindsTheFoundation_WhenOnlyWhatItBuildsChanged()
    {
        var blueprintVersion = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = NewEnvironment(owner.Id, actor.Id);
        var first = environment.PublishNewVersion(
            "1.0.0", blueprintVersion, Hosting.On(ATarget), null, false, null, null, null, "seeded", actor.Id);
        _database.Context.Environments.Add(environment);

        var instance = Realise(environment, first, SlotDefinition.DefaultSlotName, owner.Id, actor.Id);
        instance.RecordObservedState(Built(instance.Desired), DateTimeOffset.UtcNow, actor.Id);
        _database.Context.SlotInstances.Add(instance);

        var foundation = new FoundationInstance(
            environment.ToRef(), EnvironmentDesiredState.ForFoundation(first), owner.Id, actor.Id);
        foundation.RecordObservedState(Built(foundation.Desired), DateTimeOffset.UtcNow, actor.Id);
        _database.Context.FoundationInstances.Add(foundation);
        await _database.Context.SaveChangesAsync();

        // A republish that changes what the foundation is built from — here, the account — and not the slot.
        var second = environment.PublishNewVersion(
            "2.0.0", blueprintVersion, Hosting.On(AnotherTarget), null, false, null, null, null, "moved", actor.Id);
        foundation.SetDesiredState(EnvironmentDesiredState.ForFoundation(second), actor.Id);
        instance.SetDesiredState(
            EnvironmentDesiredState.For(second, second.FindSlot(SlotDefinition.DefaultSlotName)!),
            actor.Id);
        await _database.Context.SaveChangesAsync();

        Assert.IsTrue(foundation.IsOutOfDate);
        Assert.IsFalse(instance.IsOutOfDate);

        await using var reading = _database.NewContext();
        var behind = await new EnvironmentInstanceRepository(reading).GetOutOfDateAsync();

        Assert.AreEqual(foundation.Id, behind.Single().Id);
    }

    // Why: the defect a per-slot comparison exists to fix. A republish that changes only a declaration — a
    // published output, which no run builds — leaves the realisation exactly what it should be, and
    // reporting it as out of date would send a reconciler to re-run a production plan to change nothing.
    [TestMethod]
    public async Task ARepublishThatBuildsNothingNew_IsNotOutOfDate()
    {
        var blueprintVersion = EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = NewEnvironment(owner.Id, actor.Id);
        var first = environment.PublishNewVersion(
            "1.0.0", blueprintVersion, Hosting.On(ATarget), null, false, null, null, null, "seeded", actor.Id);
        _database.Context.Environments.Add(environment);

        var instance = Realise(environment, first, SlotDefinition.DefaultSlotName, owner.Id, actor.Id);
        instance.RecordObservedState(Built(instance.Desired), DateTimeOffset.UtcNow, actor.Id);
        _database.Context.SlotInstances.Add(instance);
        await _database.Context.SaveChangesAsync();

        var second = environment.PublishNewVersion(
            "2.0.0", blueprintVersion, Hosting.On(ATarget), null, false, null,
            [new EnvironmentOutput("ingressDomain", "\"new.example.com\"")],
            null, "changed an output", actor.Id);
        instance.SetDesiredState(
            EnvironmentDesiredState.For(second, second.FindSlot(SlotDefinition.DefaultSlotName)!),
            actor.Id);

        Assert.IsFalse(instance.IsOutOfDate);
        Assert.AreEqual(second.Id, instance.Desired.EnvironmentVersionRef.Id);
    }

    // ── Read store ──

    [TestMethod]
    public async Task EnvironmentReadStore_GetById_ProjectsTheEffectiveVersionAndItsSlots()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = NewEnvironment(owner.Id, actor.Id, type: EnvironmentType.Dedicated);
        environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
            [
                new SlotDefinition("de", [SlotDimension.Of("country", "DE")]),
                new SlotDefinition("se", [SlotDimension.Of("country", "SE")])
            ],
            [new EnvironmentOutput("ingressDomain", "\"example.com\"")],
            null, "seeded", actor.Id);
        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new EnvironmentReadStore(reading);
        var model = await store.GetByIdAsync(environment.Id);

        Assert.IsNotNull(model);
        Assert.AreEqual("prod", model.Name);
        Assert.AreEqual(EnvironmentType.Dedicated, model.Type);
        Assert.AreEqual("prod", model.Stage);

        var versions = (await store.GetVersionsForEnvironmentsAsync([environment.Id]))[environment.Id].ToList();
        var effective = versions.Single(version => version.IsEffective);
        Assert.HasCount(2, effective.Slots);
        Assert.AreEqual("ingressDomain", effective.DeclaredOutputs.Single().Name);
    }

    // Why: the Portal lists an environment's versions in the order the read store gives them. Read oldest first, the
    // version anybody is working on sat at the bottom of a list that only grows.
    [TestMethod]
    public async Task EnvironmentReadStore_ListsAnEnvironmentsVersionsNewestFirst()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = NewEnvironment(owner.Id, actor.Id, type: EnvironmentType.Dedicated);
        foreach (var tag in new[] { "1.0.0", "1.0.1" })
        {
            environment.PublishNewVersion(
                tag, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
                [new SlotDefinition("de", [SlotDimension.Of("country", "DE")])],
                [], null, "seeded", actor.Id);
        }
        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var versions = (await new EnvironmentReadStore(reading).GetVersionsForEnvironmentsAsync([environment.Id]))[environment.Id].ToList();

        CollectionAssert.AreEqual(new[] { "1.0.1", "1.0.0" }, versions.Select(version => version.VersionTag).ToArray());
    }

    [TestMethod]
    public async Task EnvironmentReadStore_GetVersionTags_NamesEachVersionAskedFor()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = NewEnvironment(owner.Id, actor.Id, type: EnvironmentType.Dedicated);
        var published = environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false, [new SlotDefinition("de", [])], [], null, "seeded", actor.Id);
        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var tags = await new EnvironmentReadStore(reading).GetVersionTagsAsync([published.Id, Guid.CreateVersion7()]);

        Assert.HasCount(1, tags);
        Assert.AreEqual("1.0.0", tags[published.Id]);
    }

    // Why: a draft must not be effective. Nothing may realise from a version still under review, or
    // staging a change to an environment would take effect before anyone had reviewed it.
    [TestMethod]
    public async Task EnvironmentReadStore_ADraftedVersion_IsNotEffective()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = NewEnvironment(owner.Id, actor.Id);
        environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false, null, null, null, "seeded", actor.Id);
        environment.DraftNewVersion(
            "2.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
            [new SlotDefinition("de", [SlotDimension.Of("country", "DE")])],
            null, null, "proposed", actor.Id);
        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var versions = (await new EnvironmentReadStore(reading)
            .GetVersionsForEnvironmentsAsync([environment.Id]))[environment.Id].ToList();

        Assert.HasCount(2, versions);
        Assert.AreEqual("1.0.0", versions.Single(version => version.IsEffective).VersionTag);
        Assert.IsFalse(versions.Single(version => version.VersionTag == "2.0.0").IsResolvable);
    }

    // Why: the versions field promises newest first, and a page that starts a new version from the first one listed
    // relies on it. Ordered by tag, "1.9" would sort before "1.10".
    [TestMethod]
    public async Task EnvironmentReadStore_ListsVersionsNewestFirst_NotByTag()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = NewEnvironment(owner.Id, actor.Id);
        foreach (var tag in new[] { "1.9", "1.10" })
        {
            environment.PublishNewVersion(
                tag, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false, null, null, null, "seeded", actor.Id);
        }

        environment.DraftNewVersion(
            "2.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
            null, null, null, "proposed", actor.Id);
        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var versions = (await new EnvironmentReadStore(reading)
            .GetVersionsForEnvironmentsAsync([environment.Id]))[environment.Id].ToList();

        Assert.AreSequenceEqual(["2.0", "1.10", "1.9"], [.. versions.Select(version => version.VersionTag)]);
    }

    [TestMethod]
    public async Task EnvironmentReadStore_List_FiltersByStageAndType()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.Environments.AddRange(
            NewEnvironment(owner.Id, actor.Id, "prod", EnvironmentType.Dedicated),
            NewEnvironment(owner.Id, actor.Id, "staging", EnvironmentType.Shared, EnvironmentStage.Staging),
            NewEnvironment(owner.Id, actor.Id, "dev", EnvironmentType.Shared, EnvironmentStage.Development));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new EnvironmentReadStore(reading);

        var production = await store.ListAsync(new ListEnvironmentsFilter(Stage: "prod"), Everything);
        Assert.AreEqual("prod", production.Items.Single().Name);

        var shared = await store.ListAsync(new ListEnvironmentsFilter(Type: "Shared"), Everything);
        Assert.HasCount(2, shared.Items);
    }

    // Why: the environment-instance read store is what the Platform module lists. A realisation missing
    // from it is a slot nobody can see is running.
    [TestMethod]
    public async Task EnvironmentInstanceReadStore_GetForEnvironments_ProjectsEveryRealisation()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var target = TestData.ExecutionTarget(owner.Id, actor.Id);
        _database.Context.ExecutionTargets.Add(target);

        var environment = NewEnvironment(owner.Id, actor.Id);
        var version = environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false,
            [
                new SlotDefinition("de", [SlotDimension.Of("country", "DE")]),
                new SlotDefinition("se", [SlotDimension.Of("country", "SE")])
            ],
            null, null, "seeded", actor.Id);
        _database.Context.Environments.Add(environment);
        _database.Context.SlotInstances.AddRange(
            Realise(environment, version, "de", owner.Id, actor.Id, target.Id),
            Realise(environment, version, "se", owner.Id, actor.Id));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var byEnvironment = await new EnvironmentInstanceReadStore(reading)
            .GetForEnvironmentsAsync([environment.Id]);

        var instances = byEnvironment[environment.Id].OrderBy(model => model.SlotName).ToList();
        Assert.HasCount(2, instances);
        Assert.AreEqual(target.Id, instances[0].Targets.Single().TargetId);
        // The unbound slot is declared and realised but has nowhere to run yet, which is a real state.
        Assert.IsEmpty(instances[1].Targets);
    }
}
