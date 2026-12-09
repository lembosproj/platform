using GreenDonut.Data;
using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Delivery;
using Lembos.Orchestrator.Infrastructure.ReadStores.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Microsoft.EntityFrameworkCore;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// WorkloadInstance is where the Module's whole point lives: both sides of the state recorded separately, and the
/// gap between them as the platform's actual workload. These tests care most about drift being asked and
/// answered by exactly one definition.
/// </summary>
[TestClass]
public class WorkloadInstanceTests
{
    /// <summary>One page that holds every row these tests make.</summary>
    private static readonly PagingArguments Everything = new(50);

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    /// <summary>
    /// An artifact is always pinned: the domain requires one for a component instance, because without it
    /// there is nothing to run. Defaulted rather than passed per test so that invariant stays out of the way
    /// of what each test is actually about.
    /// </summary>
    private static DesiredState Desired(
        Guid blueprintVersionId,
        Guid? artifactId = null,
        string? parameters = null) =>
        new(EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersionId),
            EntityRef.To(InfrastructureEntityTypes.Artifact, artifactId ?? Guid.CreateVersion7()),
            null, null, parameters ?? Values(2));

    /// <summary>
    /// An observed state that mirrors <paramref name="desired"/> on everything <c>Matches</c> compares —
    /// blueprint version, artifact, resolved values. Health is varied per test
    /// because it is deliberately excluded from that comparison.
    /// </summary>
    private static ObservedState Mirroring(
        DesiredState desired,
        HealthStatus health = HealthStatus.Healthy,
        string? parameters = null) =>
        new(desired.BlueprintVersionRef,
            desired.ArtifactRef,
            parameters ?? desired.InputsJson,
            health,
            "agent");

    /// <summary>
    /// Resolved values, as a instance carries them. A replica count is one of several a blueprint may
    /// take, and is used here only because it reads clearly in a test about something else.
    /// </summary>
    private static string Values(int replicas) => $$"""{"replicas":{{replicas}}}""";

    /// <summary>
    /// Has <paramref name="instance"/> deployed, and a drift check find <paramref name="count"/> resources changed
    /// outside Lembos — drift as the aggregate has it.
    /// </summary>
    private static void CheckedAndFoundDrift(WorkloadInstance instance, int count = 1)
    {
        var deployment = new Deployment(
            EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
            instance.Desired.BlueprintVersionRef, BlueprintToolType.Terraform,
            new TerraformContext(TerraformState.Platform, "env/de/component", []), null, null, null, null, null, []);

        instance.RecordDeployment(deployment, rollsBack: false, null);
        instance.RecordDriftCheck(
            new DriftFinding(deployment.MadeBy, EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()),
                DateTimeOffset.UtcNow, count),
            null);
    }

    private async Task<(WorkloadInstance WorkloadInstance, Guid ActorId)> SeedWorkloadInstanceAsync(
        DesiredState? desired = null,
        string slotName = "de")
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = new DeliveryEnvironment(
            QualifiedName.Default("prod"), EnvironmentType.Shared, EnvironmentStage.Production,
            owner.Id, null, actor.Id);
        environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7())), null, false,
            [new SlotDefinition(slotName, [new SlotDimension("country", "DE")])],
            null, null, "seeded", actor.Id);
        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();
        var environmentInstanceId = Guid.CreateVersion7();

        var instance = WorkloadInstance.For(
            InstanceType.Component,
            EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.Environment, environment.Id),
            environmentInstanceId,
            slotName,
            desired ?? Desired(Guid.CreateVersion7()),
            owner.Id,
            actor.Id);
        _database.Context.WorkloadInstances.Add(instance);
        await _database.Context.SaveChangesAsync();

        return (instance, actor.Id);
    }

    // Why: Desired and Observed are two owned types side by side, each holding several optional refs. If
    // either mapped wrongly, drift would be computed against something that never round-tripped.
    [TestMethod]
    public async Task WorkloadInstance_RoundTripsBothHalvesOfTheState()
    {
        var blueprintVersionId = Guid.CreateVersion7();
        var artifactId = Guid.CreateVersion7();
        var (instance, _) = await SeedWorkloadInstanceAsync(Desired(blueprintVersionId, artifactId, parameters: Values(3)));

        instance.RecordObservedState(
            new ObservedState(
                instance.Desired.BlueprintVersionRef,
                instance.Desired.ArtifactRef,
                Values(3),
                HealthStatus.Healthy,
                "kube-agent"),
            DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.WorkloadInstances.SingleAsync(candidate => candidate.Id == instance.Id);

        Assert.AreEqual(blueprintVersionId, stored.Desired.BlueprintVersionRef.Id);
        Assert.AreEqual(artifactId, stored.Desired.ArtifactRef?.Id);
        Assert.AreEqual(Values(3), stored.Desired.InputsJson);
        Assert.AreEqual(blueprintVersionId, stored.Observed.BlueprintVersionRef?.Id);
        Assert.AreEqual(Values(3), stored.Observed.InputsJson);
        Assert.AreEqual(HealthStatus.Healthy, stored.Observed.Health);
        Assert.AreEqual("kube-agent", stored.Observed.ReportedBy);
        Assert.IsFalse(stored.HasDrifted);
    }

    // Why: a instance nothing has reported on is not drifting — it is unobserved. Treating "no report yet"
    // as drift would fill the reconciliation list with everything ever created.
    [TestMethod]
    public async Task WorkloadInstance_BeforeAnyObservation_IsAwaitingObservationRatherThanDrifted()
    {
        var (instance, _) = await SeedWorkloadInstanceAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.WorkloadInstances.SingleAsync(candidate => candidate.Id == instance.Id);

        Assert.IsTrue(stored.AwaitingFirstObservation);
        // Lifecycle is Pending until something is observed, and drift only applies to Live workloadInstances.
        Assert.AreEqual(InstanceLifecycle.Pending, stored.Lifecycle);
        Assert.IsFalse(stored.HasDrifted);
    }

    // Why: values published but never deployed leave desired ahead of observed, which is precisely the case the whole
    // Module exists to make visible — as out of date, not drift: what stands is what Lembos applied (ADR005).
    [TestMethod]
    public async Task WorkloadInstance_WhenDesiredMovesAheadOfObserved_IsOutOfDate_NotDrifted()
    {
        var blueprintVersionId = Guid.CreateVersion7();
        var (instance, actorId) = await SeedWorkloadInstanceAsync(Desired(blueprintVersionId));

        instance.RecordObservedState(Mirroring(instance.Desired), DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();
        Assert.IsFalse(instance.HasDrifted);

        // New values are asked for; nothing has been deployed yet.
        instance.SetDesiredState(
            Desired(blueprintVersionId, instance.Desired.ArtifactRef!.Id, Values(7)),
            actorId);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.WorkloadInstances.SingleAsync(candidate => candidate.Id == instance.Id);

        Assert.IsTrue(stored.IsOutOfDate);
        Assert.IsFalse(stored.HasDrifted);
    }

    // Why: health is deliberately excluded from drift. A instance running exactly what was asked for while
    // unhealthy has failed, not drifted — and conflating them would make every incident look like a
    // configuration problem.
    [TestMethod]
    public async Task WorkloadInstance_UnhealthyButMatching_HasNotDrifted()
    {
        var blueprintVersionId = Guid.CreateVersion7();
        var (instance, _) = await SeedWorkloadInstanceAsync(Desired(blueprintVersionId));

        instance.RecordObservedState(
            Mirroring(instance.Desired, HealthStatus.Unhealthy), DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.WorkloadInstances.SingleAsync(candidate => candidate.Id == instance.Id);

        Assert.IsFalse(stored.HasDrifted);
        Assert.IsFalse(stored.IsHealthy);
    }

    // Why: the triple is the instance's identity. A second instance for the same subject in the same slot
    // would give one thing two desired states with nothing to choose between them.
    [TestMethod]
    public async Task WorkloadInstance_SecondWorkloadInstanceForTheSameSubjectAndSlot_IsRejectedByTheDatabase()
    {
        var (instance, _) = await SeedWorkloadInstanceAsync();

        _database.Context.WorkloadInstances.Add(WorkloadInstance.For(
            instance.Type, instance.SubjectRef, instance.EnvironmentRef,
            instance.EnvironmentInstanceId, instance.SlotName, Desired(Guid.CreateVersion7()),
            instance.OwnerId, null));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _database.Context.SaveChangesAsync());
    }

    [TestMethod]
    public async Task WorkloadInstanceRepository_GetByKey_FindsTheOneWorkloadInstanceForThatTriple()
    {
        var (instance, _) = await SeedWorkloadInstanceAsync();

        await using var reading = _database.NewContext();
        var repository = new WorkloadInstanceRepository(reading);

        Assert.IsNotNull(await repository.GetByKeyAsync(
            instance.SubjectRef, instance.EnvironmentRef.Id, instance.SlotName));
        Assert.IsNull(await repository.GetByKeyAsync(
            instance.SubjectRef, instance.EnvironmentRef.Id, "nowhere"));
    }

    // Why: the drift list must contain what was changed outside Lembos and nothing else — an instance behind what it is
    // asked to run is out of date, not drifted, and a pending or terminating one is not drifting whatever its states say.
    [TestMethod]
    public async Task WorkloadInstanceRepository_GetDrifted_ListsOnlyLiveWorkloadInstancesACheckFoundChanged()
    {
        var blueprintVersionId = Guid.CreateVersion7();
        var (matching, actorId) = await SeedWorkloadInstanceAsync(Desired(blueprintVersionId), "matching");
        matching.RecordObservedState(Mirroring(matching.Desired), DateTimeOffset.UtcNow);

        // A live instance whose observed state lags behind.
        var environment = await _database.Context.Environments
            .Include(candidate => candidate.Versions).FirstAsync();

        var drifted = WorkloadInstance.For(
            InstanceType.Component,
            EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.Environment, environment.Id),
            Guid.CreateVersion7(), "drifted", Desired(blueprintVersionId, parameters: Values(5)),
            matching.OwnerId, actorId);
        _database.Context.WorkloadInstances.Add(drifted);
        await _database.Context.SaveChangesAsync();
        // Desired asks for 5 replicas; only 2 are running: out of date.
        drifted.RecordObservedState(Mirroring(drifted.Desired, parameters: Values(2)), DateTimeOffset.UtcNow);
        // What stands where everything matches was changed by hand, as a check found.
        CheckedAndFoundDrift(matching);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new WorkloadInstanceRepository(reading);
        var result = await repository.GetDriftedAsync();

        Assert.HasCount(1, result);
        Assert.AreEqual(matching.Id, result.Single().Id);
    }

    // Why: a stale instance is one the platform has lost sight of, which is worse than one it knows is
    // wrong — so never-observed counts as stale rather than being filtered out.
    [TestMethod]
    public async Task WorkloadInstanceRepository_GetStale_IncludesNeverObservedLiveWorkloadInstances()
    {
        var blueprintVersionId = Guid.CreateVersion7();
        var (observed, _) = await SeedWorkloadInstanceAsync(Desired(blueprintVersionId), "fresh");
        observed.RecordObservedState(Mirroring(observed.Desired), DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new WorkloadInstanceRepository(reading);

        // Nothing is stale as of an hour ago...
        Assert.IsEmpty(await repository.GetStaleAsync(DateTimeOffset.UtcNow.AddHours(-1)));
        // ...but everything live is stale as of an hour from now.
        Assert.HasCount(1, await repository.GetStaleAsync(DateTimeOffset.UtcNow.AddHours(1)));
    }

    // ── Read store ──

    // Why: quarantining a build says which slots still run it. A slot rolled forward past it runs something else, so what
    // counts is the deployment that stands, not every place the build ever reached.
    [TestMethod]
    public async Task APlacementRunsABuild_WhereItsStandingDeploymentRunsIt()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        scenario.Placement.RecordDeployment(
            new Deployment(
                EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
                scenario.BlueprintVersionRef(), BlueprintToolType.Helm, new HelmContext("checkout", "default"), null,
                scenario.Artifact.ToRef(), null, null, null, []),
            rollsBack: false, scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var store = new WorkloadInstanceReadStore(reading);

        // Then
        Assert.AreEqual(scenario.Placement.Id, (await store.ListRunningAsync(scenario.Artifact.Id)).Single().Id);
        Assert.IsEmpty(await store.ListRunningAsync(Guid.CreateVersion7()));
    }

    /// <summary>A deployment made by some group, from what is named: what stands at a level once it is recorded.</summary>
    private static Deployment Deployed(
        DeliveryScenario scenario, EntityRef? specVersion = null, EntityRef? environmentVersion = null) =>
        new(
            EntityRef.To(AutomationEntityTypes.GroupExecution, Guid.CreateVersion7()), DateTimeOffset.UtcNow,
            scenario.BlueprintVersionRef(), BlueprintToolType.Helm, new HelmContext("checkout", "default"), null,
            scenario.Artifact.ToRef(), specVersion, environmentVersion, null, []);

    // Why: a spec version's row says where it runs now. A placement rolled forward past it runs the newer one, so what
    // counts is the deployment that stands, not every version that was ever deployed there.
    [TestMethod]
    public async Task ASpecVersionRuns_WhereAPlacementsStandingDeploymentWasMadeFromIt()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var spec = new InstanceSpec(InstanceSpecType.Component, scenario.Component.ToRef(), scenario.OwnerId, scenario.ActorId);
        var first = spec.PublishNewVersion("1.0.0", scenario.BlueprintVersionRef(), null, scenario.ActorId);
        var second = spec.PublishNewVersion("1.1.0", scenario.BlueprintVersionRef(), null, scenario.ActorId);
        _database.Context.InstanceSpecs.Add(spec);
        scenario.Placement.RecordDeployment(
            Deployed(scenario, specVersion: EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, first.Id)), rollsBack: false, scenario.ActorId);
        scenario.Placement.RecordDeployment(
            Deployed(scenario, specVersion: EntityRef.To(DeliveryEntityTypes.InstanceSpecVersion, second.Id)), rollsBack: false, scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var running = await new WorkloadInstanceReadStore(reading).CountRunningSpecVersionsAsync([first.Id, second.Id]);

        // Then
        Assert.AreEqual(1, running[second.Id]);
        Assert.IsFalse(running.ContainsKey(first.Id));
    }

    // Why: an environment version's row says which of its levels stand built from it, as a spec version's says where it
    // runs.
    [TestMethod]
    public async Task AnEnvironmentVersionIsBuiltIn_TheLevelsWhoseStandingDeploymentWasMadeFromIt()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        scenario.SlotInstance.RecordDeployment(
            Deployed(scenario, environmentVersion: EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, scenario.EnvironmentVersion.Id)),
            rollsBack: false, scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var built = await new EnvironmentInstanceReadStore(reading).CountBuiltFromVersionsAsync([scenario.EnvironmentVersion.Id]);

        // Then
        Assert.AreEqual(new EnvironmentVersionUseDto(Foundation: false, Slots: 1), built[scenario.EnvironmentVersion.Id]);
    }

    // Why: a blueprint version's row says how many use it, which is what to ask before withdrawing it: a subject whose
    // version in force is made from it, not one whose older version was.
    [TestMethod]
    public async Task ABlueprintVersionIsUsedBy_TheSubjectsWhoseVersionInForceIsMadeFromIt()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var spec = new InstanceSpec(InstanceSpecType.Component, scenario.Component.ToRef(), scenario.OwnerId, scenario.ActorId);
        spec.PublishNewVersion("1.0.0", scenario.BlueprintVersionRef(), null, scenario.ActorId);
        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var used = await new BlueprintReadStore(reading).CountSubjectsUsingAsync([scenario.BlueprintVersion.Id, Guid.CreateVersion7()]);

        // Then
        Assert.AreEqual(1, used[scenario.BlueprintVersion.Id]);
        Assert.HasCount(1, used);
    }

    [TestMethod]
    public async Task WorkloadInstanceReadStore_GetById_ProjectsBothStatesAndTheDerivedFlags()
    {
        var blueprintVersionId = Guid.CreateVersion7();
        var (instance, _) = await SeedWorkloadInstanceAsync(Desired(blueprintVersionId, parameters: Values(4)));
        instance.RecordObservedState(
            Mirroring(instance.Desired, HealthStatus.Degraded, Values(2)), DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new WorkloadInstanceReadStore(reading);
        var response = await store.GetByIdAsync(instance.Id);

        Assert.IsNotNull(response);
        Assert.AreEqual(InstanceType.Component, response.Type);
        Assert.AreEqual(CatalogEntityTypes.Component, response.SubjectType);
        Assert.AreEqual("de", response.SlotName);
        Assert.AreEqual(Values(4), response.Desired.InputsJson);
        Assert.AreEqual(Values(2), response.Observed.InputsJson);
        Assert.AreEqual("Degraded", response.Observed.Health);
        // The resolved values differ, so this is out of date rather than merely poor health, and not drift.
        Assert.IsTrue(response.IsOutOfDate);
        Assert.IsFalse(response.HasDrifted);
        Assert.IsFalse(response.IsHealthy);
    }

    // Why: a placement in a draining slot is the one its owner has to act on, and the home page lists exactly
    // these. The slot's state is a fact of the environment's version, so it is read there and said on the placement.
    [TestMethod]
    public async Task WorkloadInstanceReadStore_ListsPlacementsInDrainingSlots_AndSaysSoOnEach()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database, slotName: "us");
        var deadline = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        scenario.Environment.PublishNewVersion(
            "1.1.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(scenario.ExecutionTarget.ToRef()), null, false,
            [new SlotDefinition("us", null), new SlotDefinition("eu", null)],
            null, null, "a second slot", scenario.ActorId);
        scenario.SlotInstance.Drain(deadline, null, scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new WorkloadInstanceReadStore(reading);

        var mustLeave = await store.ListInDrainingSlotsAsync();
        var placement = (await store.GetByIdAsync(scenario.Placement.Id))!;

        Assert.AreEqual(scenario.Placement.Id, mustLeave.Single().Id);
        Assert.IsTrue(placement.MustLeave);
        Assert.AreEqual("Draining", placement.SlotStatus);
        Assert.AreEqual(deadline, placement.SlotDrainingUntil);
    }

    // Why: the red alert on a component's or a resource's page is the server's to raise, so every page says the same:
    // overdue is a placement that has to leave a slot whose deadline has passed, never one whose deadline is ahead.
    [TestMethod]
    public async Task WorkloadInstanceReadStore_SaysAPlacementIsOverdue_OnlyOnceItsSlotsDeadlineHasPassed()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database, slotName: "us");
        scenario.SlotInstance.Drain(DateTimeOffset.UtcNow.AddDays(-1), null, scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        await using (var reading = _database.NewContext())
            Assert.IsTrue((await new WorkloadInstanceReadStore(reading).GetByIdAsync(scenario.Placement.Id))!.IsOverdue);

        scenario.SlotInstance.Drain(DateTimeOffset.UtcNow.AddDays(1), null, scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        await using (var reading = _database.NewContext())
            Assert.IsFalse((await new WorkloadInstanceReadStore(reading).GetByIdAsync(scenario.Placement.Id))!.IsOverdue);
    }

    // Why: a placement already on its way out has been acted on. Listing it would send its owner to do again what
    // is being done, and a slot nobody drains has nothing to say.
    [TestMethod]
    public async Task WorkloadInstanceReadStore_ListsNeitherALeavingPlacement_NorOneInASchedulableSlot()
    {
        var scenario = await DeliveryScenario.SeedAsync(_database, slotName: "us");

        await using (var reading = _database.NewContext())
        {
            var placement = (await new WorkloadInstanceReadStore(reading).GetByIdAsync(scenario.Placement.Id))!;
            Assert.AreEqual("Schedulable", placement.SlotStatus);
            Assert.IsFalse(placement.MustLeave);
        }

        scenario.Environment.PublishNewVersion(
            "1.1.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(scenario.ExecutionTarget.ToRef()), null, false,
            [new SlotDefinition("us", null), new SlotDefinition("eu", null)],
            null, null, "a second slot", scenario.ActorId);
        scenario.SlotInstance.Drain(until: null, reason: null, scenario.ActorId);
        scenario.Placement.StartTerminating("moved to eu", scenario.ActorId);
        await _database.Context.SaveChangesAsync();

        await using var later = _database.NewContext();
        var store = new WorkloadInstanceReadStore(later);

        Assert.IsEmpty(await store.ListInDrainingSlotsAsync());
        Assert.IsFalse((await store.GetByIdAsync(scenario.Placement.Id))!.MustLeave);
    }

    // Why: the drift list is what a check found changed outside Lembos. An instance merely behind what it is asked to
    // run is out of date; listed as drifted, it would send someone looking for a hand edit nobody made.
    [TestMethod]
    public async Task WorkloadInstanceReadStore_ListDrifted_ListsWhatACheckFound_NotWhatIsOutOfDate()
    {
        var blueprintVersionId = Guid.CreateVersion7();
        var (changed, actorId) = await SeedWorkloadInstanceAsync(Desired(blueprintVersionId, parameters: Values(3)));
        changed.RecordObservedState(Mirroring(changed.Desired), DateTimeOffset.UtcNow);
        CheckedAndFoundDrift(changed, count: 2);

        var behind = WorkloadInstance.For(
            InstanceType.Component, EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7()), changed.EnvironmentRef,
            Guid.CreateVersion7(), "de", Desired(blueprintVersionId, parameters: Values(5)), changed.OwnerId, actorId);
        _database.Context.WorkloadInstances.Add(behind);
        await _database.Context.SaveChangesAsync();
        behind.RecordObservedState(Mirroring(behind.Desired, parameters: Values(1)), DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new WorkloadInstanceReadStore(reading);
        var drifted = await store.ListDriftedAsync();

        var summary = drifted.Single();
        Assert.AreEqual(changed.Id, summary.Id);
        Assert.IsTrue(summary.HasDrifted);
        Assert.IsFalse(summary.IsOutOfDate);
        Assert.IsTrue((await store.GetByIdAsync(behind.Id))!.IsOutOfDate);
    }

    [TestMethod]
    public async Task WorkloadInstanceReadStore_List_FiltersByEnvironmentLifecycleAndHealth()
    {
        var blueprintVersionId = Guid.CreateVersion7();
        var (instance, _) = await SeedWorkloadInstanceAsync(Desired(blueprintVersionId));
        instance.RecordObservedState(Mirroring(instance.Desired), DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new WorkloadInstanceReadStore(reading);

        Assert.AreEqual(1, (await store.ListAsync(
            new ListWorkloadInstancesFilter(EnvironmentId: instance.EnvironmentRef.Id), Everything)).TotalCount);
        Assert.AreEqual(1, (await store.ListAsync(new ListWorkloadInstancesFilter(Lifecycle: "Live"), Everything)).TotalCount);
        Assert.AreEqual(1, (await store.ListAsync(new ListWorkloadInstancesFilter(Health: "Healthy"), Everything)).TotalCount);
        Assert.AreEqual(0, (await store.ListAsync(new ListWorkloadInstancesFilter(Health: "Unhealthy"), Everything)).TotalCount);
        Assert.IsEmpty((await store.ListAsync(new ListWorkloadInstancesFilter(DriftedOnly: true), Everything)).Items);
    }

    // Why: this is the filter the Portal always sends. A component's page asks "where is my service running"
    // by subject, and that was the one filter the test above did not cover — so a predicate the provider
    // could not translate at all shipped, and every delivery tab on every component page answered
    // "Unexpected error." rather than a list.
    //
    // An EntityRef is persisted through a value converter into a single string column. Nothing can see
    // through a converter to a property of the value, so `SubjectRef.Id == id` throws at translation time
    // rather than returning nothing — which is why an empty sample hid it: there were no rows either way,
    // but the query never got as far as looking.
    [TestMethod]
    public async Task WorkloadInstanceReadStore_List_FiltersBySubject()
    {
        var (instance, _) = await SeedWorkloadInstanceAsync();
        var subjectId = instance.SubjectRef.Id;

        await using var reading = _database.NewContext();
        var store = new WorkloadInstanceReadStore(reading);

        Assert.AreEqual(
            1,
            (await store.ListAsync(new ListWorkloadInstancesFilter(SubjectId: subjectId), Everything)).TotalCount);

        // A different subject matches nothing rather than everything: a filter that silently stopped
        // filtering would show one component the whole estate.
        Assert.AreEqual(
            0,
            (await store.ListAsync(new ListWorkloadInstancesFilter(SubjectId: Guid.CreateVersion7()), Everything)).TotalCount);
    }
}
