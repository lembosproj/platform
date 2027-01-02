using GreenDonut.Data;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows.Releases;

/// <summary>
/// A component's release is one workflow along its spec version's path (ADR015): made from one build, it enters each
/// destination as a resource's release does, and moves the placement there to its build when it enters.
/// </summary>
/// <remarks>Each request is committed on its own, as the pipeline commits it.</remarks>
[TestClass]
public class ComponentReleaseTests
{
    /// <summary>One page that holds every row these tests make.</summary>
    private static readonly PagingArguments Everything = new(50);

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private static CreateComponentReleaseCommandHandler Maker(OrchestratorDbContext context, Guid actorId) =>
        new(new ComponentRepository(context),
            new ResourceRepository(context),
            new SoftwareSystemRepository(context),
            new ArtifactRepository(context),
            new InstanceSpecRepository(context),
            new BlueprintRepository(context),
            new EnvironmentRepository(context),
            new EnvironmentInstanceRepository(context),
            new PlacementRuleRepository(context),
            new WorkloadInstanceRepository(context),
            new StateFileRepository(context),
            new WorkflowRepository(context),
            new GroupExecutionRepository(context),
            new TestPrincipal(actorId),
            new TestOwnershipGuard());

    private static PassReleaseDestinationsCommandHandler Passer(OrchestratorDbContext context) =>
        WorkflowFixtures.ReleaseDestinationsPasser(context);

    /// <summary>
    /// The scenario, with a rule admitting the component everywhere and a published spec version placing it in the
    /// scenario's one slot, where it already stands.
    /// </summary>
    private async Task<DeliveryScenario> SeedAsync(string? slotName = null)
    {
        var scenario = await DeliveryScenario.SeedAsync(_database, slotName: slotName);

        // The triggers act as the platform, which places what they enter as its author.
        _database.Context.Principals.Add(ServiceAccount.CreatePlatform(PlatformPrincipal.Id, PlatformPrincipal.Name));
        _database.Context.PlacementRules.Add(TestData.PlacementRule(
            scenario.OwnerId, scenario.ActorId, "floor", environment: EnvironmentSelector.Any));

        var spec = new InstanceSpec(InstanceSpecType.Component, scenario.Component.ToRef(), scenario.OwnerId, scenario.ActorId);
        spec.PublishNewVersion(
            "1.0.0", scenario.BlueprintVersionRef(), null, scenario.ActorId,
            intent: PlacementIntent.Of(new PlacementIntentEntry(scenario.Environment.ToRef(), [scenario.SlotName])));

        _database.Context.InstanceSpecs.Add(spec);
        await _database.Context.SaveChangesAsync();

        return scenario;
    }

    /// <summary>A second build of the scenario's component, which a release ships; a third has a digest of its own.</summary>
    private async Task<Guid> NewBuildAsync(DeliveryScenario scenario, string tag = "1.4.2", char digest = '7')
    {
        var build = TestData.Artifact(
            scenario.OwnerId, scenario.ActorId, scenario.Component.Id, digest: "sha256:" + new string(digest, 64), tag: tag);
        _database.Context.Artifacts.Add(build);
        await _database.Context.SaveChangesAsync();

        return build.Id;
    }

    private async Task<CreateComponentReleaseResult> ReleaseAsync(
        DeliveryScenario scenario, Guid artifactId, string? description = null, Guid? specVersionId = null)
    {
        await using var writing = _database.NewContext();

        var made = await Maker(writing, scenario.ActorId).Handle(
            new CreateComponentReleaseCommand(scenario.Component.Id, artifactId, specVersionId, description), CancellationToken.None);

        await writing.SaveChangesAsync();
        return made;
    }

    private async Task PassAsync(DeliveryScenario scenario)
    {
        await using var writing = _database.NewContext();

        await Passer(writing).Handle(
            new PassReleaseDestinationsCommand(CatalogEntityTypes.Component, scenario.Component.Id), CancellationToken.None);
        await writing.SaveChangesAsync();
    }

    private Task<GroupExecution> GroupAsync(Guid workflowId, string key) => VersionProvisions.GroupAsync(_database, workflowId, key);

    private static string Entering(DeliveryScenario scenario) =>
        DestinationStepGroup.EnteringKeyOf(IntentReleasePath.KeyOf(scenario.Environment));

    private static string Deploying(DeliveryScenario scenario) =>
        ReleaseStepGroup.KeyAt(IntentReleasePath.KeyOf(scenario.Environment), scenario.SlotName);

    // ── Made from a build ──

    // Why: a component's release is one workflow from the moment it is made: its whole path laid out, each deploy group
    // carrying the build, and named by when it was made so the component's page tells two apart.
    [TestMethod]
    public async Task ReleasingABuild_MakesOneWorkflowAlongThePath_WhoseDeployGroupsCarryTheBuild()
    {
        // Given
        var scenario = await SeedAsync();
        var build = await NewBuildAsync(scenario);

        // When
        var made = await ReleaseAsync(scenario, build, "Fixes the checkout timeout.");

        // Then
        await using var reading = _database.NewContext();
        var release = (ReleaseWorkflow)(await new WorkflowRepository(reading).GetAsync(made.Id))!;
        var deploy = release.InstanceStepGroups.OfType<ReleaseStepGroup>().Single();

        Assert.IsTrue(release.WalksPath);
        Assert.AreEqual(build, release.ArtifactRef!.Id);
        Assert.AreEqual(made.Name, release.Name);
        Assert.StartsWith($"{scenario.Component.Name.Namespace}/", made.Name);
        Assert.AreEqual("Fixes the checkout timeout.", release.Description);
        Assert.AreEqual(Deploying(scenario), deploy.Key);
        Assert.AreEqual(build, deploy.ArtifactRef!.Id);
        Assert.AreEqual(InstanceType.Component, deploy.Level);
        Assert.IsTrue((await GroupAsync(made.Id, Entering(scenario))).IsReached);
    }

    // Why: a draining slot takes no rollout, so a release of a version naming it would walk its path and pass the
    // slot by in silence. Refusing it, with what to do instead, is what makes the owner publish a version that leaves
    // the slot — the one way it empties, since nothing is torn down for them.
    [TestMethod]
    public async Task ReleasingAVersionPlacedInADrainingSlot_IsRefused()
    {
        // Given
        var scenario = await SeedAsync(slotName: "us");

        await using (var writing = _database.NewContext())
        {
            var slot = (await new EnvironmentInstanceRepository(writing).GetAsync(scenario.SlotInstance.Id))!;
            slot.Drain(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), null, scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        // When
        await using var refusing = _database.NewContext();
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => Maker(refusing, scenario.ActorId)
            .Handle(new CreateComponentReleaseCommand(scenario.Component.Id, scenario.Artifact.Id), CancellationToken.None)
            .AsTask());

        // Then
        Assert.Contains("slot 'us'", refused.Message);
        Assert.Contains("no longer names the slot", refused.Message);
    }

    // ── Entering a destination ──

    // Why: what should run in a slot is the placement's intent. Entering a destination moves it to the release's build,
    // so drift and the next plan compare against what the release ships, not what stood before.
    [TestMethod]
    public async Task EnteringADestination_MovesThePlacementToTheReleasesBuild_AndBindsItsDeployGroup()
    {
        // Given
        var scenario = await SeedAsync();
        var build = await NewBuildAsync(scenario);
        var made = await ReleaseAsync(scenario, build);

        // When
        await PassAsync(scenario);

        // Then
        await using var reading = _database.NewContext();
        var placement = (await new WorkloadInstanceRepository(reading).GetAsync(scenario.Placement.Id))!;
        var deploy = await GroupAsync(made.Id, Deploying(scenario));

        Assert.AreEqual(build, placement.Desired.ArtifactRef!.Id);
        Assert.IsTrue(deploy.IsReached);
        Assert.AreEqual(scenario.Placement.Id, deploy.InstanceId);
    }

    // Why: a build's page lists where it was deployed and which slots run it now. Read from runs, both went empty once
    // releases became workflows.
    [TestMethod]
    public async Task ABuildsDeploys_AreItsReleasesDeployGroups_AndTheLatestWorkAtThePlacementIsTheDeploy()
    {
        // Given
        var scenario = await SeedAsync();
        var build = await NewBuildAsync(scenario);
        var made = await ReleaseAsync(scenario, build);

        // When
        await PassAsync(scenario);

        // Then
        await using var reading = _database.NewContext();
        var store = new GroupExecutionReadStore(reading);
        var deploy = await GroupAsync(made.Id, Deploying(scenario));

        var deploys = await store.ListCarryingAsync(build, new PagingArguments(10));
        Assert.AreEqual(1, deploys.TotalCount);
        Assert.AreEqual(deploy.Id, deploys.Items.Single().Id);
        Assert.AreEqual(scenario.SlotName, deploys.Items.Single().SlotName);
        Assert.AreEqual(InstanceType.Component, deploys.Items.Single().InstanceType);

        var latest = await store.GetLatestAtAsync([scenario.Placement.Id]);
        Assert.AreEqual(deploy.Id, latest[scenario.Placement.Id].Id);
    }

    // Why: a build's Rollouts tab reads its deploys a cursor page at a time (ADR009). They are paged in memory, because
    // which attempt is a workflow's latest is read across its rows, and a cursor there must hold as a database's does: a
    // deploy made while a reader pages is newest, so it lands before the cursor and the next page neither repeats a row
    // nor skips one.
    [TestMethod]
    public async Task ABuildsDeploys_PagedByCursor_SkipsNothingAndRepeatsNothing_WhenItDeploysAgain()
    {
        // Given
        var scenario = await SeedAsync();
        var build = await NewBuildAsync(scenario);
        for (var count = 0; count < 3; count++)
        {
            await ReleaseAsync(scenario, build);
            await PassAsync(scenario);
            await Task.Delay(20);
        }

        var before = await DeploysAsync(build, new PagingArguments(50));

        // When
        var first = await DeploysAsync(build, new PagingArguments(1));
        var made = await ReleaseAsync(scenario, build);
        await PassAsync(scenario);
        var second = await DeploysAsync(build, new PagingArguments(1, after: first.CreateCursor(first.Entries[^1])));
        var after = await DeploysAsync(build, new PagingArguments(50));

        // Then
        Assert.HasCount(3, before);
        Assert.AreEqual((await GroupAsync(made.Id, Deploying(scenario))).Id, after[0].Id);
        Assert.AreSequenceEqual([before[0].Id], [.. first.Select(deploy => deploy.Id)]);
        Assert.AreSequenceEqual([before[1].Id], [.. second.Select(deploy => deploy.Id)]);
    }

    private async Task<Page<GroupExecutionSummaryDto>> DeploysAsync(Guid build, PagingArguments paging)
    {
        await using var reading = _database.NewContext();
        return await new GroupExecutionReadStore(reading).ListCarryingAsync(build, paging);
    }

    // Why: quarantine stops a build from shipping. A release whose build was quarantined after it was made must deploy
    // it nowhere else, and say why, rather than wait for something that is not going to lift by itself.
    [TestMethod]
    public async Task ABuildQuarantinedSinceTheReleaseWasMade_FailsTheDestination()
    {
        // Given
        var scenario = await SeedAsync();
        var build = await NewBuildAsync(scenario);
        var made = await ReleaseAsync(scenario, build);

        await using (var writing = _database.NewContext())
        {
            var artifact = (await new ArtifactRepository(writing).GetAsync(build))!;
            artifact.Quarantine("CVE-2026-0001.", scenario.ActorId);
            await writing.SaveChangesAsync();
        }

        // When
        await PassAsync(scenario);

        // Then
        var destination = await GroupAsync(made.Id, Entering(scenario));
        Assert.AreEqual(StepStatus.Failed, destination.FindStep(Keys.Destination)!.Status);
        Assert.Contains("CVE-2026-0001.", destination.FindStep(Keys.Destination)!.Error!);
        Assert.IsFalse((await GroupAsync(made.Id, Deploying(scenario))).IsReached);
    }

    // ── Abandoning it ──

    // Why: a release given up stops where it stands. Its parts that had not ended are cancelled with the reason, so
    // nothing after them is reached and the page says why.
    [TestMethod]
    public async Task AbandoningARelease_CancelsWhatHasNotEnded_WithTheReason()
    {
        // Given
        var scenario = await SeedAsync();
        var made = await ReleaseAsync(scenario, await NewBuildAsync(scenario));

        // When
        await using (var writing = _database.NewContext())
        {
            await new AbandonReleaseCommandHandler(
                    new WorkflowRepository(writing), new GroupExecutionRepository(writing), DeliveryScenario.Subjects(writing),
                    new TestPrincipal(scenario.ActorId), new TestOwnershipGuard())
                .Handle(new AbandonReleaseCommand(made.Id, "Wrong build."), CancellationToken.None);
            await writing.SaveChangesAsync();
        }

        // Then
        var destination = await GroupAsync(made.Id, Entering(scenario));
        Assert.AreEqual(StepStatus.Cancelled, destination.Status);
        Assert.AreEqual("Wrong build.", destination.CancellationReason);

        // Read as abandoned, by whom and why, and offering no retry.
        await using var reading = _database.NewContext();
        var read = await new GetWorkflowQueryHandler(
                new WorkflowRepository(reading), DeliveryScenario.Details(reading), DeliveryScenario.ActivitySubjects(reading))
            .Handle(new GetWorkflowQuery(made.Id), CancellationToken.None);

        Assert.AreEqual("Wrong build.", read!.Abandoned?.Reason);
        Assert.AreEqual(scenario.ActorId, read.Abandoned?.By?.Id);
        Assert.IsFalse(read.CanRetry);
        Assert.IsFalse(read.CanAbandon);
    }

    // Why: once a release reached production, what stands there is the release's. Abandoning it then would leave the
    // path half walked with nothing to say it was meant.
    [TestMethod]
    public async Task AReleaseThatReachedProduction_CannotBeAbandoned()
    {
        // Given
        var scenario = await SeedAsync();
        var made = await ReleaseAsync(scenario, await NewBuildAsync(scenario));

        await using var writing = _database.NewContext();
        var release = (ReleaseWorkflow)(await new WorkflowRepository(writing).GetAsync(made.Id))!;
        release.MarkReachedProduction(null);

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => release.Abandon("Too late.", scenario.ActorId));
    }

    // ── Read as a release ──

    // Why: a release is found by its name, and an incident starts from a build: which releases shipped it. Both read the
    // workflow now, as the component's Releases tab does.
    [TestMethod]
    public async Task AComponentsRelease_IsFoundByItsName_AndByTheBuildItShips()
    {
        // Given
        var scenario = await SeedAsync();
        var build = await NewBuildAsync(scenario);
        var made = await ReleaseAsync(scenario, build);

        // When
        await using var reading = _database.NewContext();
        var reads = new ReleaseReader(
            new WorkflowRepository(reading), new GroupExecutionRepository(reading), new ComponentRepository(reading),
            new ResourceRepository(reading), new InstanceSpecRepository(reading), new EnvironmentRepository(reading));
        var byName = await reads.FindByNameAsync(made.Name, CancellationToken.None);
        var byBuild = await reads.ListOfArtifactAsync(build, CancellationToken.None);

        // Then
        Assert.AreEqual(made.Id, byName!.Id);
        Assert.AreEqual(CatalogEntityTypes.Component, byName.SubjectType);
        Assert.AreEqual(build, byName.Items.Single().ArtifactId);
        Assert.AreEqual(made.Id, byBuild.Single().Id);
    }

    /// <summary>A further published version of the component's spec, placing it where the first does.</summary>
    private async Task<Guid> PublishSpecAsync(DeliveryScenario scenario, string tag)
    {
        await using var writing = _database.NewContext();

        var spec = (await new InstanceSpecRepository(writing).GetBySubjectIdAsync(scenario.Component.Id))!;
        var version = spec.PublishNewVersion(
            tag, scenario.BlueprintVersionRef(), null, scenario.ActorId,
            intent: PlacementIntent.Of(new PlacementIntentEntry(scenario.Environment.ToRef(), [scenario.SlotName])));

        await writing.SaveChangesAsync();
        return version.Id;
    }

    private async Task<string> TitleAsync(Guid id)
    {
        await using var reading = _database.NewContext();

        var read = await new GetWorkflowQueryHandler(
                new WorkflowRepository(reading), DeliveryScenario.Details(reading), DeliveryScenario.ActivitySubjects(reading))
            .Handle(new GetWorkflowQuery(id), CancellationToken.None);

        return read!.Title;
    }

    // Why: a build's page answers where it went. Its Activity is the releases that carry it, whatever else its component
    // released; listed by its component, a build's page showed every release of every build.
    [TestMethod]
    public async Task ABuildsActivity_IsTheReleasesThatCarryIt()
    {
        // Given
        var scenario = await SeedAsync();
        var build = await NewBuildAsync(scenario, tag: "1.1.0");
        var other = await NewBuildAsync(scenario, tag: "1.2.0", digest: '8');
        var carrying = await ReleaseAsync(scenario, build);
        await ReleaseAsync(scenario, other);

        // When
        await using var reading = _database.NewContext();
        var reader = new TestPrincipal(scenario.ActorId)
        {
            Permissions = [Permission.Parse(PermissionNames.InfrastructureArtifactsRead)]
        };
        var listed = await new ListActivityQueryHandler(
                new WorkflowReadStore(reading), new WorkflowRepository(reading), DeliveryScenario.Details(reading, reader),
                DeliveryScenario.ActivitySubjects(reading, reader))
            .Handle(new ListActivityQuery(new ListActivityFilter(build), Everything), CancellationToken.None);
        var counted = await new CountActivityQueryHandler(new WorkflowRepository(reading), DeliveryScenario.ActivitySubjects(reading, reader))
            .Handle(new CountActivityQuery(build), CancellationToken.None);

        // Then
        Assert.AreSequenceEqual([carrying.Id], [.. listed.Items.Select(row => row.Id)]);
        Assert.AreEqual(1, counted.Total);
    }

    // Why: a build is mostly released again with a new spec version. Titled by its build alone, its two releases would
    // read the same on the component's page; the revision tells them apart where the build is the same.
    [TestMethod]
    public async Task AComponentsRelease_IsTitledByItsBuildAndSpecVersion_AndASecondOfTheSameBuildByItsRevision()
    {
        // Given
        var scenario = await SeedAsync();
        var build = await NewBuildAsync(scenario, tag: "1.1.0");
        var first = await ReleaseAsync(scenario, build);
        var respecified = await PublishSpecAsync(scenario, "1.0.1");

        // When
        var second = await ReleaseAsync(scenario, build, specVersionId: respecified);

        // Then
        Assert.AreEqual("Release 1.1.0 with spec 1.0.0", await TitleAsync(first.Id));
        Assert.AreEqual("Release 1.1.0 with spec 1.0.1 (r2)", await TitleAsync(second.Id));
        Assert.EndsWith("-1-1-0-r2", second.Name, "The release's name stays its identifier.");
    }
}
