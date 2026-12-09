using GreenDonut.Data;
using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Infrastructure.Artifacts;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.ReadStores.Infrastructure;

namespace Lembos.Orchestrator.Application.Tests.ReadStores;

[TestClass]
public class InfrastructureReadStoreTests
{
    /// <summary>One page that holds every row these tests make.</summary>
    private static readonly PagingArguments Everything = new(50);

    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private async Task<(Guid ActorId, Guid OwnerId, Guid ComponentId)> SeedComponentAsync()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();
        var component = TestData.Component(owner.Id, actor.Id, system.Id);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();
        return (actor.Id, owner.Id, component.Id);
    }

    // Why: an executor holds a version and needs the blueprint around it — the artifact path is built from the
    // blueprint's name, which a version has no copy of. Without this lookup the worker asked for a blueprint
    // by a version's id, which is a well-formed request for something that does not exist: it answered null,
    // and every resource run refused itself with "blueprint version no longer exists" about the version
    // it had just been handed.
    [TestMethod]
    public async Task BlueprintReadStore_GetVersionTags_NamesEachVersionAskedFor_AndNothingElse()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.Blueprint(owner.Id, actor.Id);
        var first = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), new HelmTool(version: "3.16.0"), null, null, null, "stable", actor.Id);
        var second = blueprint.PublishNewVersion(
            "1.1.0", TestData.Source(), new HelmTool(version: "3.16.0"), null, null, null, "stable", actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();

        // When
        var tags = await new BlueprintReadStore(reading).GetVersionTagsAsync([second.Id, Guid.CreateVersion7()]);

        // Then
        Assert.HasCount(1, tags);
        Assert.AreEqual("1.1.0", tags[second.Id]);
        Assert.IsFalse(tags.ContainsKey(first.Id));
    }

    [TestMethod]
    public async Task BlueprintReadStore_GetByVersionId_FindsTheBlueprintAVersionBelongsTo()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.Blueprint(owner.Id, actor.Id);

        var published = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), new HelmTool(version: "3.16.0"),
            null, null, null, "stable", actor.Id);

        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BlueprintReadStore(reading);

        // When
        var found = await store.GetByVersionIdAsync(published.Id);

        // Then
        Assert.IsNotNull(found);
        Assert.AreEqual(blueprint.Id, found.Id);
        Assert.AreEqual("default/web-service", found.QualifiedName);

        // And the blueprint's own id is not a version id, which is the mistake this replaced.
        Assert.IsNull(await store.GetByVersionIdAsync(blueprint.Id));
    }

    [TestMethod]
    public async Task BlueprintReadStore_GetById_ProjectsEveryVersionWithItsSourceAndRunnability()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.WorkloadBlueprint(owner.Id, actor.Id);
        var published = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), new HelmTool(version: "3.16.0"),
            null, null, null, "stable", actor.Id);
        blueprint.DraftNewVersion("2.0.0", TestData.Source(), null, "next", actor.Id);
        blueprint.RecordVersionAvailability(
            published.Id, BlueprintVersionAvailability.Available, null, "sha256:resolved", DateTimeOffset.UtcNow);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BlueprintReadStore(reading);
        var response = await store.GetByIdAsync(blueprint.Id);

        Assert.IsNotNull(response);
        Assert.AreEqual("default/web-service", response.QualifiedName);
        Assert.AreEqual(BlueprintType.Component, response.Type);
        Assert.AreEqual(BlueprintToolType.Helm, response.ToolType);

        // Versions are a batched field on the schema's Blueprint type, and the runnable tag is a resolver
        // over them — neither is a column, so a list of blueprints never loads their history.
        var versions = (await store.GetVersionsForBlueprintsAsync([response.Id]))[response.Id].ToList();
        Assert.HasCount(2, versions);

        var stable = versions.Single(version => version.VersionTag == "1.0.0");
        Assert.AreEqual(VersionStatus.Published, stable.Status);
        Assert.AreEqual(BlueprintVersionAvailability.Available, stable.AvailabilityStatus);
        Assert.IsTrue(stable.IsRunnable);
        Assert.AreEqual("Oci", stable.Tool.Source!.Type);
        Assert.AreEqual(BlueprintToolType.Helm, stable.Tool.Type);

        var draft = versions.Single(version => version.VersionTag == "2.0.0");
        Assert.IsFalse(draft.IsRunnable);
        Assert.AreEqual("1.0.0", versions.Where(version => version.IsRunnable).Max(version => version.VersionTag));
    }

    // Why: a list of versions read the same line on every row. Each says who published it and when — a draft, who
    // started it — and a version given up says why, so two versions read apart.
    [TestMethod]
    public async Task BlueprintReadStore_AVersion_SaysWhoStartedAndPublishedIt_AndWhyItWasWithdrawn()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.WorkloadBlueprint(owner.Id, actor.Id);
        blueprint.PublishNewVersion("1.0.0", TestData.Source(), new HelmTool(version: "3.16.0"), null, null, null, "stable", actor.Id);
        var broken = blueprint.PublishNewVersion(
            "1.1.0", TestData.Source(), new HelmTool(version: "3.16.0"), null, null, null, "broken", actor.Id);
        blueprint.WithdrawVersion(broken.Id, "It leaks its secrets.", actor.Id);
        blueprint.DraftNewVersion("2.0.0", TestData.Source(), null, "next", actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var versions = (await new BlueprintReadStore(reading).GetVersionsForBlueprintsAsync([blueprint.Id]))[blueprint.Id]
            .ToDictionary(version => version.VersionTag);

        // Then
        var stable = versions["1.0.0"].Audit!;
        Assert.AreEqual(actor.Name, stable.PublishedBy!.Name);
        Assert.IsNotNull(stable.PublishedAt);
        Assert.IsNull(stable.Reason);

        var draft = versions["2.0.0"].Audit!;
        Assert.IsNull(draft.PublishedAt);
        Assert.AreEqual(actor.Name, draft.CreatedBy!.Name);

        Assert.AreEqual("It leaks its secrets.", versions["1.1.0"].Audit!.Reason);
    }

    // Why: a workload's inputs and outputs are its one tool's, and every page reads them there. Served anywhere else —
    // once as rows at an empty-string level — every page that asked for a workload's own inputs found none: its blueprint
    // read "Takes nothing", and a spec draft's values read as strays to clear.
    [TestMethod]
    public async Task BlueprintReadStore_AWorkloadsInputsAndOutputs_AreServedOnItsTool()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.WorkloadBlueprint(owner.Id, actor.Id);
        blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), new HelmTool(version: "3.16.0"),
            [Declare.SuppliedBy(InputProvider.Spec, "replicas", """{"type":"integer"}""")],
            [Declare.OutputReading("endpoint", "values.endpoint")], null, "stable", actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var version = (await new BlueprintReadStore(reading).GetVersionsForBlueprintsAsync([blueprint.Id]))[blueprint.Id].Single();

        Assert.AreEqual("replicas", version.Tool.Inputs.Single().Name);
        Assert.AreEqual("endpoint", version.Tool.Outputs.Single().Name);
    }

    // Why: an environment blueprint's page shows each level's artifact apart. Read only as the version's one answer,
    // the foundation's card would show the slot level's refusal as its own.
    [TestMethod]
    public async Task BlueprintReadStore_GetVersions_ProjectsEachLevelsArtifactAnswer_AndNoneWhereNeverChecked()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var zone = TestData.EnvironmentBlueprint(owner.Id, actor.Id);
        static BlueprintArtifactSource Source(string path) =>
            new GitSource("https://github.com/acme/zones", "v2.0.0", path);

        var checkedVersion = zone.DraftNewVersion(
            "2.0.0", Source("modules/zone"), null, null, actor.Id,
            composition: new BlueprintComposition(new TerraformTool(Source("modules/slot")), []));
        zone.DraftNewVersion("3.0.0", Source("modules/zone"), null, null, actor.Id);
        zone.RecordVersionAvailability(
            checkedVersion.Id, BlueprintVersionAvailability.Unauthorized, "Slot level: asked for credentials", "sha256:own",
            DateTimeOffset.UtcNow,
            own: new ArtifactFound(BlueprintVersionAvailability.Available, null),
            slot: new ArtifactFound(BlueprintVersionAvailability.Unauthorized, "asked for credentials"));
        _database.Context.Blueprints.Add(zone);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BlueprintReadStore(reading);

        // When
        var versions = (await store.GetVersionsForBlueprintsAsync([zone.Id]))[zone.Id].Cast<EnvironmentBlueprintVersionDto>().ToList();

        // Then
        var found = versions.Single(version => version.VersionTag == "2.0.0");
        Assert.AreEqual(BlueprintVersionAvailability.Unauthorized, found.AvailabilityStatus);
        Assert.AreEqual(new ArtifactFoundDto(BlueprintVersionAvailability.Available, null), found.FoundationArtifact);
        Assert.AreEqual(new ArtifactFoundDto(BlueprintVersionAvailability.Unauthorized, "asked for credentials"), found.SlotArtifact);

        var never = versions.Single(version => version.VersionTag == "3.0.0");
        Assert.IsNull(never.FoundationArtifact);
        Assert.IsNull(never.SlotArtifact);
    }

    // Why: the list advertises what a placement may pin. A published version a later check could not find
    // must not appear as runnable, or the list would offer something that fails at execution time.
    [TestMethod]
    public async Task BlueprintReadStore_List_OnlyAdvertisesConfirmedAvailableVersions()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var unprobed = TestData.Blueprint(owner.Id, actor.Id, "unprobed");
        var gone = unprobed.PublishNewVersion("1.0.0", TestData.Source(), null, null, null, null, null, actor.Id);
        unprobed.RecordVersionAvailability(
            gone.Id, BlueprintVersionAvailability.NotFound, "deleted upstream", null, DateTimeOffset.UtcNow);

        var probed = TestData.Blueprint(owner.Id, actor.Id, "probed");
        var version = probed.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, null, null, null, actor.Id);
        probed.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null, "sha256:resolved", DateTimeOffset.UtcNow);

        _database.Context.Blueprints.AddRange(unprobed, probed);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BlueprintReadStore(reading);
        var page = await store.ListAsync(new ListBlueprintsFilter(), Everything);

        Assert.AreEqual(2, page.TotalCount);

        var versions = await store.GetVersionsForBlueprintsAsync([.. page.Items.Select(item => item.Id)]);
        Assert.DoesNotContain(ver => ver.IsRunnable, versions[unprobed.Id]);
        Assert.AreEqual("1.0.0", versions[probed.Id].Single(ver => ver.IsRunnable).VersionTag);
    }

    [TestMethod]
    public async Task BlueprintReadStore_List_FiltersByTypeAndToolType()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.Blueprints.AddRange(
            TestData.Blueprint(owner.Id, actor.Id, "web", BlueprintType.Component, BlueprintToolType.Helm),
            TestData.Blueprint(owner.Id, actor.Id, "pg", BlueprintType.Resource, BlueprintToolType.Terraform),
            TestData.Blueprint(owner.Id, actor.Id, "vpc", BlueprintType.Environment, BlueprintToolType.Terraform));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new BlueprintReadStore(reading);

        Assert.AreEqual(1, (await store.ListAsync(new ListBlueprintsFilter(Type: "Component"), Everything)).TotalCount);
        Assert.AreEqual(2, (await store.ListAsync(new ListBlueprintsFilter(ToolType: "Terraform"), Everything)).TotalCount);
        Assert.AreEqual(1, (await store.ListAsync(
            new ListBlueprintsFilter(Type: "Environment", ToolType: "Terraform"), Everything)).TotalCount);
    }

    [TestMethod]
    public async Task ArtifactReadStore_GetById_ProjectsProvenanceAndCoordinate()
    {
        var (actorId, ownerId, componentId) = await SeedComponentAsync();
        var artifact = TestData.Artifact(ownerId, actorId, componentId);
        _database.Context.Artifacts.Add(artifact);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ArtifactReadStore(reading);
        var response = await store.GetByIdAsync(artifact.Id);

        Assert.IsNotNull(response);
        Assert.AreEqual(componentId, response.ComponentId);
        Assert.AreEqual($"{artifact.Repository}@{artifact.Digest}", response.Coordinate);
        Assert.AreEqual("github.com/lembos/checkout", response.Provenance.SourceRepository);
        Assert.IsFalse(response.IsSigned);
        Assert.IsTrue(response.IsDeployable);
    }

    // Why: the deployable list is the picker a deployment chooses from. Offering a quarantined artifact
    // would let a blocked build ship.
    [TestMethod]
    public async Task ArtifactReadStore_ListDeployable_ExcludesQuarantinedAndOrdersNewestFirst()
    {
        var (actorId, ownerId, componentId) = await SeedComponentAsync();
        var older = TestData.Artifact(ownerId, actorId, componentId, digest: "sha256:" + new string('1', 64));
        var newer = TestData.Artifact(ownerId, actorId, componentId, digest: "sha256:" + new string('2', 64));
        var blocked = TestData.Artifact(ownerId, actorId, componentId, digest: "sha256:" + new string('3', 64));
        blocked.Quarantine("CVE-2026-0001", actorId);
        _database.Context.Artifacts.AddRange(older, newer, blocked);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ArtifactReadStore(reading);
        var deployable = await store.ListDeployableAsync(componentId, 50);

        Assert.HasCount(2, deployable);
        Assert.DoesNotContain(item => item.Id == blocked.Id, deployable);
        // PublishedAt is set at construction, so the later-constructed artifact sorts first.
        Assert.IsGreaterThanOrEqualTo(deployable[1].PublishedAt, deployable[0].PublishedAt);
    }

    [TestMethod]
    public async Task ArtifactReadStore_ListDeployable_ClampsAnOversizedLimit()
    {
        var (actorId, ownerId, componentId) = await SeedComponentAsync();
        _database.Context.Artifacts.Add(TestData.Artifact(ownerId, actorId, componentId));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ArtifactReadStore(reading);

        Assert.HasCount(1, await store.ListDeployableAsync(componentId, 100_000));
        Assert.HasCount(1, await store.ListDeployableAsync(componentId, 0));
    }

    [TestMethod]
    public async Task ArtifactReadStore_List_FiltersByComponentAndStatus()
    {
        var (actorId, ownerId, componentId) = await SeedComponentAsync();
        var available = TestData.Artifact(ownerId, actorId, componentId, digest: "sha256:" + new string('1', 64));
        var blocked = TestData.Artifact(ownerId, actorId, componentId, digest: "sha256:" + new string('2', 64));
        blocked.Quarantine("bad build", actorId);
        _database.Context.Artifacts.AddRange(available, blocked);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ArtifactReadStore(reading);

        Assert.AreEqual(2, (await store.ListAsync(new ListArtifactsFilter(ComponentId: componentId), Everything)).TotalCount);
        Assert.AreEqual(1, (await store.ListAsync(new ListArtifactsFilter(Status: "Quarantined"), Everything)).TotalCount);
        Assert.AreEqual(0, (await store.ListAsync(new ListArtifactsFilter(ComponentId: Guid.CreateVersion7()), Everything)).TotalCount);
    }

    [TestMethod]
    public async Task ExecutionTargetReadStore_GetById_ProjectsCapabilitiesAndAcceptance()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var target = TestData.ExecutionTarget(owner.Id, actor.Id, capabilities: ["kubernetes", "gpu"]);
        _database.Context.ExecutionTargets.Add(target);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ExecutionTargetReadStore(reading);
        var response = await store.GetByIdAsync(target.Id);

        Assert.IsNotNull(response);
        Assert.AreEqual("default/aws-prod", response.QualifiedName);
        Assert.AreEqual("aws", response.Provider);
        Assert.AreEqual(ExecutionTargetStatus.Active, response.Status);
        Assert.IsTrue(response.IsAcceptingWork);
        Assert.AreSequenceEqual(["kubernetes", "gpu"], [.. response.Capabilities]);
    }

    [TestMethod]
    public async Task ExecutionTargetReadStore_List_FiltersByProviderTypeAndCapability()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.ExecutionTargets.AddRange(
            TestData.ExecutionTarget(owner.Id, actor.Id, "aws-eu", capabilities: ["hardened-runtime"]),
            TestData.ExecutionTarget(owner.Id, actor.Id, "aws-us", capabilities: ["hardened-runtime", "gpu"]),
            TestData.ExecutionTarget(
                owner.Id, actor.Id, "cluster-dc",
                ExecutionTargetType.KubernetesCluster, ["bare-metal"]));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ExecutionTargetReadStore(reading);

        // Provider is derived from the target's type rather than stored, so filtering by it has to
        // resolve to the types that yield it.
        Assert.AreEqual(2, (await store.ListAsync(new ListExecutionTargetsFilter(Provider: "aws"), Everything)).TotalCount);
        Assert.AreEqual(
            1,
            (await store.ListAsync(new ListExecutionTargetsFilter(Type: "KubernetesCluster"), Everything)).TotalCount);
        // Capability is filtered after materialisation because it lives in a converted JSON column, so it
        // narrows the page rather than the count.
        var byCapability = await store.ListAsync(new ListExecutionTargetsFilter(Capability: "gpu"), Everything);
        Assert.HasCount(1, byCapability.Items);
        Assert.AreEqual("default/aws-us", byCapability.Items.Single().QualifiedName);
    }

    // Why: a target's "Generated here" was every target's first page filtered on the Portal, so children past
    // that page went missing from the list and from its count.
    [TestMethod]
    public async Task ExecutionTargetReadStore_List_FiltersByParent()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var parent = TestData.ExecutionTarget(owner.Id, actor.Id, "aws-prod");
        var unrelated = TestData.ExecutionTarget(owner.Id, actor.Id, "aws-dev");
        _database.Context.ExecutionTargets.AddRange(
            parent, unrelated, Generated(parent, "prod-eu", owner.Id), Generated(parent, "prod-us", owner.Id));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var store = new ExecutionTargetReadStore(reading);

        // When
        var children = await store.ListAsync(new ListExecutionTargetsFilter(ParentId: parent.Id), Everything);
        var none = await store.ListAsync(new ListExecutionTargetsFilter(ParentId: unrelated.Id), Everything);

        // Then
        Assert.AreEqual(2, children.TotalCount);
        Assert.AreSequenceEqual(
            ["default/prod-eu", "default/prod-us"], [.. children.Items.Select(child => child.QualifiedName)]);
        Assert.AreEqual(0, none.TotalCount);
    }

    private static ExecutionTarget Generated(ExecutionTarget parent, string name, Guid ownerId) =>
        ExecutionTarget.Generate(
            QualifiedName.Default(name), CredentialMethod.EksIamTokenExchange,
            new KubernetesClusterConnection(
                "https://cluster.example", "Q0E=", "orders", eks: new EksCluster(name, "eu-north-1")),
            parent, EntityRef.To("environment", Guid.CreateVersion7()), Guid.CreateVersion7(), null,
            ownerId, null, null);
}
