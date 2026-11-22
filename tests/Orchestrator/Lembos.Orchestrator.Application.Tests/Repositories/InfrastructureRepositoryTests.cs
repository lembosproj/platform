using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence.Converters;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Repositories;

[TestClass]
public class InfrastructureRepositoryTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: a credential's identity is one JSON column, read back through its type's own constructor. A type the
    // converter writes and cannot read again would fail every page and every issue that loads the credential.
    [TestMethod]
    public async Task Credential_EveryTypesIdentity_IsReadBackAsItWasWritten()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var written = Enum.GetValues<CredentialType>()
            .Select(type => CredentialIdentity.For(
                type,
                username: "bot",
                appId: type is CredentialType.TeamsBot or CredentialType.AzureServicePrincipal or CredentialType.AzureAmbient
                    ? "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d"
                    : "42",
                apiUrl: "https://ghe.example.test/api/v3",
                hostKeyFingerprint: "SHA256:+DiY3wvvV6TuJJhbpZisF/zLDA0zPMSvHdkr4UvCOqU",
                tenantId: type == CredentialType.TeamsBot ? "72f988bf-86f1-41af-91ab-2d7cd011db47" : "contoso",
                roleArn: "arn:aws:iam::123456789012:role/deployer",
                externalId: "lembos",
                clientCertificate: "-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----",
                url: type == CredentialType.SmtpRelay ? "smtp://mail.example.test:587" : "https://gitlab.example.test",
                host: "git.example.test:2222",
                emulatorUrl: "https://localstack.example.test:4566",
                serverUrl: "https://k8s.example.test:6443",
                certificateAuthority: "Q0E=",
                accountId: "023e105f4ecef8ad9ca31a8372d0c353",
                serviceAccount: "deploy@acme-sandbox.iam.gserviceaccount.com"))
            .ToList();

        foreach (var identity in written)
        {
            _database.Context.Credentials.Add(Credential.Register(
                QualifiedName.Default(identity.Type.ToString().ToLowerInvariant()),
                identity,
                identity.HoldsSecret ? new ProtectedSecret("ciphertext", "test", DateTimeOffset.UtcNow) : null,
                owner.Id,
                null,
                actor.Id));
        }

        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var read = await reading.Credentials.ToListAsync();

        foreach (var identity in written)
            Assert.AreEqual(identity, read.Single(credential => credential.Type == identity.Type).Identity);
    }

    // Why: promoting a checked candidate moved the candidate's own instance into Source. EF Core tracks an owned
    // instance as the navigation it was loaded through, so the save failed with "the same entity is being tracked
    // as different entity types" — and no source checked through the Portal could ever become a version's source.
    // Each step in a context of its own, as the propose command and the check's result arrive.
    [TestMethod]
    public async Task BlueprintVersion_ACheckedCandidate_IsSavedAsTheSource()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.Blueprint(owner.Id, actor.Id, type: BlueprintType.Component);
        var draft = blueprint.DraftNewVersion("2.6.0", copyFrom: null, description: null, createdByUserId: actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();
        var source = TestData.Source(digest: null);

        await using (var proposing = _database.NewContext())
        {
            var stored = await proposing.Blueprints.Include(candidate => candidate.Versions)
                .SingleAsync(candidate => candidate.Id == blueprint.Id);
            stored.ProposeDraftSource(draft.Id, level: null, source, actor.Id);
            await proposing.SaveChangesAsync();
        }

        await using (var recording = _database.NewContext())
        {
            var stored = await recording.Blueprints.Include(candidate => candidate.Versions)
                .SingleAsync(candidate => candidate.Id == blueprint.Id);
            stored.RecordDraftSourceCheck(
                draft.Id, source, BlueprintVersionAvailability.Available, null, "sha256:abcdef", DateTimeOffset.UtcNow);
            // Through the repository, as the handler does: attaching the graph is what met the instance twice.
            new BlueprintRepository(recording).Update(stored);
            await recording.SaveChangesAsync();
        }

        await using var reading = _database.NewContext();
        var version = (await reading.Blueprints.Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == blueprint.Id)).Versions.Single();

        Assert.AreEqual(source, version.Tool.Source);
        Assert.IsNull(version.CandidateSource);
    }

    // Why: a blueprint version has owned value objects mapped to real columns — source, tool — and its
    // contract as rows in tables of their own, a reference decomposed into its scope and path. Any one of them
    // mapping wrongly makes a version unusable, and only a round trip proves them.
    [TestMethod]
    public async Task BlueprintVersion_RoundTripsSourceToolAndContract()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.Blueprint(owner.Id, actor.Id, type: BlueprintType.Resource);
        blueprint.PublishNewVersion(
            "1.4.2",
            TestData.Source("sha256:abcdef"),
            new TerraformTool(version: "1.9.5"),
            inputs:
            [
                Declare.SuppliedBy(InputProvider.Spec, "cidr", """{"type":"string"}""", required: true),
                Declare.Members("tags", InputProvider.Spec,
                    ("environment", "environment.name"), ("tier", "environment.outputs.tier"))
            ],
            outputs: [Declare.OutputPublished("vpc_id")],
            pinnedDigest: null,
            description: "first cut",
            publishedByUserId: actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Blueprints.Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == blueprint.Id);
        var version = stored.Versions.Single();

        Assert.AreEqual("1.4.2", version.VersionTag);
        Assert.AreEqual(VersionStatus.Published, version.Status);
        Assert.AreEqual("ghcr.io/lembos/charts", Assert.IsInstanceOfType<OciSource>(version.Tool.Source).Registry);
        Assert.AreEqual("sha256:abcdef", version.Tool.Source.Digest);
        Assert.AreEqual(BlueprintToolType.Terraform, version.Tool.Type);
        Assert.AreEqual("1.9.5", version.Tool.Version);

        var cidr = version.FindInput(level: null, "cidr")!;
        Assert.IsTrue(cidr.Required);
        Assert.AreEqual(InputProvider.Spec, cidr.Bindings.Single().Provider);
        Assert.AreEqual("""{"type":"string"}""", cidr.TypeSchema);

        var tags = version.FindInput(level: null, "tags")!;
        Assert.HasCount(2, tags.Bindings);
        Assert.AreEqual(ValueReferenceScope.EnvironmentOutputs, (tags.Bindings.Single(binding => binding.Path == "tier").Expression as ReferenceExpression)?.Reference.Type);
        Assert.AreSequenceEqual(["tier"], version.EnvironmentOutputNames(level: null));

        Assert.IsInstanceOfType<OwnOutput>(version.OutputsAt(null).Single().Source);
    }

    // Why: each level's tool is one JSON record, and what was read off a Terraform level travels inside it. Read
    // back wrongly, a run applies the wrong tool or the providers its module needs are lost.
    [TestMethod]
    public async Task BlueprintVersion_EachLevelsTool_AndWhatWasReadOffIt_RoundTrip()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.EnvironmentBlueprint(owner.Id, actor.Id);
        var draft = blueprint.DraftNewVersion(
            "1.0.0", TestData.Source(), new TerraformTool(version: "1.9.8"), null, actor.Id,
            new BlueprintComposition(new TerraformTool(TestData.Source()), []));
        blueprint.RecordDraftProviders(draft.Id, EnvironmentLevel.Foundation, new ProvidersRead(
            draft.Tool.Source!.ToString(), "sha256:foundation",
            [ProviderRequirement.For("aws", "hashicorp/aws"), ProviderRequirement.For("aws", "hashicorp/aws", "dns")]), actor.Id);
        blueprint.RecordDraftProviders(draft.Id, EnvironmentLevel.Slot, new ProvidersUnreadable(
            draft.SlotTool!.Source!.ToString(), "sha256:slot", "no module at that path"), actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Blueprints.Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == blueprint.Id);
        var version = (EnvironmentBlueprintVersion)stored.Versions.Single();

        Assert.AreEqual("1.9.8", Assert.IsInstanceOfType<TerraformTool>(version.Tool).Version);
        Assert.AreEqual(draft.ProvidersAt(EnvironmentLevel.Foundation), version.ProvidersAt(EnvironmentLevel.Foundation));
        Assert.AreEqual("aws.dns", ((ProvidersRead)version.ProvidersAt(EnvironmentLevel.Foundation)!).Requirements[1].ToString());
        Assert.IsFalse(Assert.IsInstanceOfType<TerraformTool>(version.SlotTool!).IsPinned);
        Assert.AreEqual(draft.SlotTool.Source, version.SlotTool.Source);
        Assert.AreEqual("no module at that path", ((ProvidersUnreadable)version.ProvidersAt(EnvironmentLevel.Slot)!).Reason);
    }

    // Why: each type of blueprint, and of version, is a row of one table told apart by its type, and what only one
    // type of version holds lives in columns the others leave empty. Read back as the wrong class, a landing zone would
    // lose what it builds at its slots and a component what it runs on — and a blueprint loaded by id for what only
    // its type does would be refused as the type it is.
    [TestMethod]
    public async Task EachTypeOfBlueprint_IsReadBackAsItsOwnClass_WithWhatOnlyItsVersionsHold()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var eks = new TargetGeneration(
            EnvironmentLevel.Slot, ExecutionTargetType.KubernetesCluster, CredentialMethod.EksIamTokenExchange,
            new Dictionary<string, ValueReference>
            {
                [ConnectionFields.ServerUrl] = Connection("environment.outputs.cluster_endpoint"),
                [ConnectionFields.CertificateAuthority] = Connection("environment.outputs.cluster_ca"),
                [ConnectionFields.ClusterName] = Connection("environment.outputs.cluster_name"),
                [ConnectionFields.Region] = Connection("environment.slot.dimensions.region"),
                [ConnectionFields.Namespace] = Connection("outputs.namespace")
            });
        var zone = TestData.EnvironmentBlueprint(owner.Id, actor.Id);
        var zoneDraft = zone.DraftNewVersion(
            "1.0.0", TestData.Source(), null, null, actor.Id,
            new BlueprintComposition(new TerraformTool(TestData.Source()), [eks]),
            outputs: [Declare.OutputPublished("ingress_class")],
            dimensions: [new DimensionDefinition("region", "Where the slot is built.")]);
        zone.SetDraftOutputFallback(zoneDraft.Id, "ingressClassName", "outputs.ingress_class", actor.Id);

        var component = TestData.WorkloadBlueprint(owner.Id, actor.Id, "web-service");
        var componentDraft = component.DraftNewVersion("1.0.0", TestData.Source(), null, null, actor.Id, runsOn: [zone.Id]);
        var resource = TestData.WorkloadBlueprint(
            owner.Id, actor.Id, "postgres", BlueprintType.Resource, BlueprintToolType.Terraform);
        var resourceDraft = resource.DraftNewVersion("1.0.0", TestData.Source(), null, null, actor.Id, runsOn: [zone.Id]);

        _database.Context.Blueprints.AddRange(zone, component, resource);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new BlueprintRepository(reading);

        // Each version alone first, as an environment's blueprint version or a spec's workload is loaded.
        var environment = await repository.GetVersionByIdAsync<EnvironmentBlueprintVersion>(zoneDraft.Id);
        var ofComponent = await repository.GetVersionByIdAsync<ComponentBlueprintVersion>(componentDraft.Id);
        var ofResource = await repository.GetVersionByIdAsync<ResourceBlueprintVersion>(resourceDraft.Id);

        Assert.IsNotNull(environment);
        Assert.AreEqual(zoneDraft.SlotTool, environment.SlotTool);
        Assert.AreEqual(eks, environment.GeneratesTargets.Single());
        Assert.AreEqual("outputs.ingress_class", environment.FallbackFor("ingressClassName")!.Written);
        Assert.AreEqual(new DimensionDefinition("region", "Where the slot is built."), environment.Dimensions.Single());
        Assert.AreSequenceEqual([zone.Id], ofComponent!.RunsOn);
        Assert.AreSequenceEqual([zone.Id], ofResource!.RunsOn);
        Assert.IsNull(await repository.GetVersionByIdAsync<EnvironmentBlueprintVersion>(componentDraft.Id));

        Assert.IsInstanceOfType<EnvironmentBlueprint>(await repository.GetAsync(zone.Id));
        Assert.IsInstanceOfType<ComponentBlueprint>(await repository.GetAsync(component.Id));
        Assert.IsInstanceOfType<ResourceBlueprint>(await repository.GetAsync(resource.Id));
    }

    private static ValueReference Connection(string written) =>
        ValueVocabulary.TryResolveConnectionReference(written, out var reference, out var error)
            ? reference
            : throw new InvalidOperationException(error);

    // Why: a chart's level stores its tool and nothing else, and is read back as a chart's.
    [TestMethod]
    public async Task BlueprintVersion_AChartLevel_RoundTrips_AsAChartsLevel()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.WorkloadBlueprint(owner.Id, actor.Id);
        blueprint.DraftNewVersion("1.0.0", TestData.Source(), null, null, actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Blueprints.Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == blueprint.Id);

        Assert.IsInstanceOfType<HelmTool>(stored.Versions.Single().Tool);
        Assert.IsNull(stored.Versions.Single().ProvidersAt(level: null));
    }

    // Why: a proposed source is stored apart from the source until a check finds it, and must survive being
    // read back — the worker asks for its credential by the version, from what is stored.
    [TestMethod]
    public async Task ADraftsCandidateSource_RoundTrips_ApartFromItsSource()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.EnvironmentBlueprint(owner.Id, actor.Id);
        var draft = blueprint.DraftNewVersion("1.0.0", copyFrom: null, description: null, actor.Id);
        blueprint.ProposeDraftSource(draft.Id, EnvironmentLevel.Foundation, TestData.Source(), actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = (await new BlueprintRepository(reading).GetAsync(blueprint.Id))!.Versions.Single();

        Assert.IsNull(stored.Tool.Source);
        Assert.AreEqual(TestData.Source(), stored.CandidateSource);
        Assert.AreEqual(EnvironmentLevel.Foundation, stored.CandidateLevel);
        Assert.IsTrue(stored.IsCandidateCheckPending);
    }

    // Why: a draft started from a stored version copies its source and tool, and two versions sharing one owned
    // instance cannot both be saved — the first new version anyone started in the Portal failed this way.
    [TestMethod]
    public async Task ADraftCopiedFromAStoredVersion_IsSaved()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.Blueprint(owner.Id, actor.Id);
        blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), new HelmTool(version: "3.16.2"),
            inputs: [Declare.Reads("tag", "artifact.tag", InputProvider.Spec)],
            outputs: null, pinnedDigest: null, description: null, publishedByUserId: actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var editing = _database.NewContext();
        var repository = new BlueprintRepository(editing);
        var stored = (await repository.GetAsync(blueprint.Id))!;
        stored.DraftNewVersion("1.1.0", stored.Versions.Single(), "next", actor.Id);
        repository.Update(stored);
        await editing.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var copy = (await new BlueprintRepository(reading).GetAsync(blueprint.Id))!.FindVersion("1.1.0")!;
        Assert.AreEqual(TestData.Source(), copy.Tool.Source);
        Assert.AreEqual("3.16.2", copy.Tool.Version);
        Assert.AreEqual("tag", copy.InputsAt(null).Single().Name);
    }

    // Why: a found candidate becomes the source, and moving one owned instance from one property to another is
    // what the database refuses.
    [TestMethod]
    public async Task APromotedCandidate_IsSavedAsTheSource()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.Blueprint(owner.Id, actor.Id);
        var draft = blueprint.DraftNewVersion("1.0.0", copyFrom: null, description: null, actor.Id);
        blueprint.ProposeDraftSource(draft.Id, level: null, TestData.Source(), actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var editing = _database.NewContext();
        var repository = new BlueprintRepository(editing);
        var stored = (await repository.GetAsync(blueprint.Id))!;
        stored.RecordDraftSourceCheck(
            draft.Id, TestData.Source(), BlueprintVersionAvailability.Available, null, "sha256:found", DateTimeOffset.UtcNow);
        repository.Update(stored);
        await editing.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var promoted = (await new BlueprintRepository(reading).GetAsync(blueprint.Id))!.Versions.Single();
        Assert.AreEqual(TestData.Source(), promoted.Tool.Source);
        Assert.IsNull(promoted.CandidateSource);
    }

    [TestMethod]
    public async Task Blueprint_DuplicateVersionTag_IsRejectedByTheDatabase()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.Blueprint(owner.Id, actor.Id);
        blueprint.PublishNewVersion("1.0.0", TestData.Source(), null, null, null, null, null, actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var second = _database.NewContext();
        // Bypasses the aggregate's own duplicate check to prove the index holds independently.
        second.BlueprintVersions.Add(new ComponentBlueprintVersion(blueprint.Id, "1.0.0", new HelmTool(version: null), null, actor.Id));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    // Why: "runnable" means published AND confirmed fetchable. A published version whose artifact vanished
    // upstream must stop being offered, or a placement would pin something that fails at execution
    // time after the intent was already accepted.
    [TestMethod]
    public async Task Blueprint_LatestRunnable_ExcludesAVersionThatIsNotConfirmedAvailable()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.Blueprint(owner.Id, actor.Id);
        var version = blueprint.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null, null, null, null, actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        // Published once a check found it; then the artifact went missing upstream.
        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.NotFound, "deleted upstream", null, DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();
        Assert.IsNull(blueprint.LatestRunnable);

        // Reporting Available requires the digest that was actually resolved — without it there is
        // nothing to detect a moved tag against later.
        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null, "sha256:resolved", DateTimeOffset.UtcNow);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new BlueprintRepository(reading);
        var stored = await repository.GetAsync(blueprint.Id);

        Assert.AreEqual("1.0.0", stored!.LatestRunnable?.VersionTag);
    }

    [TestMethod]
    public async Task BlueprintRepository_GetPublishedVersionsNeedingAvailabilityCheck_SkipsDrafts()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var blueprint = TestData.WorkloadBlueprint(owner.Id, actor.Id);
        blueprint.PublishNewVersion("1.0.0", TestData.Source(), null, null, null, null, null, actor.Id);
        blueprint.DraftNewVersion("2.0.0", TestData.Source(), null, null, actor.Id);
        _database.Context.Blueprints.Add(blueprint);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new BlueprintRepository(reading);
        var stale = await repository.GetPublishedVersionsNeedingAvailabilityCheckAsync(DateTimeOffset.UtcNow);

        // A draft nothing can pin does not need to be reachable yet.
        Assert.HasCount(1, stale);
        Assert.AreEqual("1.0.0", stale.Single().VersionTag);
    }

    [TestMethod]
    public async Task BlueprintRepository_GetActiveByType_ExcludesArchivedAndOtherTypes()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var component = TestData.Blueprint(owner.Id, actor.Id, "web-service", BlueprintType.Component);
        var resource = TestData.Blueprint(owner.Id, actor.Id, "postgres", BlueprintType.Resource);
        var archived = TestData.Blueprint(owner.Id, actor.Id, "legacy", BlueprintType.Component);
        archived.Archive("superseded", actor.Id);
        _database.Context.Blueprints.AddRange(component, resource, archived);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new BlueprintRepository(reading);
        var active = await repository.GetActiveByTypeAsync(BlueprintType.Component);

        Assert.HasCount(1, active);
        Assert.AreEqual(component.Id, active.Single().Id);
    }

    // Why: the digest IS the artifact's identity. Without this index, "promote the same artifact" would
    // stop meaning the same bytes and provenance claims would be unverifiable.
    [TestMethod]
    public async Task Artifact_SameDigestInSameRepository_IsRejectedByTheDatabase()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();
        var component = TestData.Component(owner.Id, actor.Id, system.Id);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();

        _database.Context.Artifacts.Add(TestData.Artifact(owner.Id, actor.Id, component.Id));
        await _database.Context.SaveChangesAsync();

        _database.Context.Artifacts.Add(TestData.Artifact(owner.Id, actor.Id, component.Id, tag: "1.4.3"));

        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _database.Context.SaveChangesAsync());
    }

    // Why: ComponentRef crosses a module boundary, so it is a converted string rather than an FK. If the
    // converter round-tripped wrongly, every artifact would appear to belong to no component.
    [TestMethod]
    public async Task Artifact_RoundTripsComponentRefAndProvenance()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();
        var component = TestData.Component(owner.Id, actor.Id, system.Id);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();

        var artifact = TestData.Artifact(owner.Id, actor.Id, component.Id);
        _database.Context.Artifacts.Add(artifact);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Artifacts.SingleAsync(candidate => candidate.Id == artifact.Id);

        Assert.AreEqual(CatalogEntityTypes.Component, stored.ComponentRef.Type);
        Assert.AreEqual(component.Id, stored.ComponentRef.Id);
        Assert.AreEqual("github.com/lembos/checkout", stored.Provenance.SourceRepository);
        Assert.AreEqual("refs/heads/main", stored.Provenance.SourceRef);
        Assert.IsFalse(stored.Provenance.IsSigned);
        Assert.IsTrue(stored.IsDeployable);
        Assert.AreEqual($"{stored.Repository}@{stored.Digest}", stored.Coordinate);
    }

    // Why: this is the supply-chain guardrail. A quarantined artifact still exists and is still readable,
    // but it must never appear in the set a deployment can choose from.
    [TestMethod]
    public async Task ArtifactRepository_GetDeployableForComponent_ExcludesQuarantinedAndUnavailable()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var system = TestData.SoftwareSystem(owner.Id, actor.Id);
        _database.Context.SoftwareSystems.Add(system);
        await _database.Context.SaveChangesAsync();
        var component = TestData.Component(owner.Id, actor.Id, system.Id);
        _database.Context.Components.Add(component);
        await _database.Context.SaveChangesAsync();

        var good = TestData.Artifact(owner.Id, actor.Id, component.Id, digest: "sha256:" + new string('1', 64));
        var bad = TestData.Artifact(owner.Id, actor.Id, component.Id, digest: "sha256:" + new string('2', 64));
        var gone = TestData.Artifact(owner.Id, actor.Id, component.Id, digest: "sha256:" + new string('3', 64));
        bad.Quarantine("CVE-2026-0001", actor.Id);
        gone.MarkUnavailable("garbage collected by the registry", actor.Id);
        _database.Context.Artifacts.AddRange(good, bad, gone);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new ArtifactRepository(reading);
        var deployable = await repository.GetDeployableForComponentAsync(component.Id);

        Assert.HasCount(1, deployable);
        Assert.AreEqual(good.Id, deployable.Single().Id);
    }

    [TestMethod]
    public async Task ExecutionTarget_RoundTripsCapabilitiesAndRejectsADuplicateName()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var target = TestData.ExecutionTarget(owner.Id, actor.Id, capabilities: ["kubernetes", "aws", "gpu"]);
        _database.Context.ExecutionTargets.Add(target);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.ExecutionTargets.SingleAsync(candidate => candidate.Id == target.Id);
        Assert.AreSequenceEqual(["kubernetes", "aws", "gpu"], [.. stored.Capabilities]);
        Assert.IsTrue(stored.HasCapability("gpu"));
        Assert.IsTrue(stored.IsAcceptingWork);

        _database.Context.ExecutionTargets.Add(TestData.ExecutionTarget(owner.Id, actor.Id));
        await Assert.ThrowsExactlyAsync<DbUpdateException>(() => _database.Context.SaveChangesAsync());
    }

    // Why: which of its vendor's clouds a target is in decides which credentials it accepts, and lives only in its
    // columns — read back as the commercial cloud, a GovCloud account would accept a key GovCloud refuses.
    [TestMethod]
    public async Task ExecutionTarget_AnAccountsPartition_IsReadBackAsItWasWritten()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var key = Credential.Register(
            QualifiedName.Default("gov-keys"), new AwsAccessKeyIdentity("AKIAEXAMPLE", AwsPartition.AwsUsGov),
            new ProtectedSecret("ciphertext", "test", DateTimeOffset.UtcNow), owner.Id, null, actor.Id);
        var target = ExecutionTarget.Register(
            QualifiedName.Default("gov-prod"), new AwsAccountConnection("000000000001", AwsPartition.AwsUsGov), key,
            [owner.Id], owner.Id, null, null, new StateBucket("gov-state", "us-gov-west-1"), actor.Id);
        _database.Context.Credentials.Add(key);
        _database.Context.ExecutionTargets.Add(target);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = (AwsAccountTarget)await reading.ExecutionTargets.SingleAsync(candidate => candidate.Id == target.Id);

        Assert.AreEqual(new AwsAccountConnection("000000000001", AwsPartition.AwsUsGov), stored.Connection);
        Assert.AreEqual(new RegisteredOrigin(key.Id, "aws-us-gov"), stored.Registered);
        Assert.IsNull(stored.Generated);
        Assert.AreEqual(new StateBucket("gov-state", "us-gov-west-1"), stored.StateBucket);
    }

    // Why: a subscription's state storage lives only in its four columns, three of them often empty. Read back without a
    // name, a level would be sent to storage made anew; read back as absent when only its location is said, state in
    // Azure would be refused there.
    [TestMethod]
    public async Task ExecutionTarget_ASubscriptionsStateStorage_IsReadBackAsItWasWritten()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var principal = Credential.Register(
            QualifiedName.Default("azure-deployer"), new AzureServicePrincipalIdentity("contoso", "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d"),
            new ProtectedSecret("ciphertext", "test", DateTimeOffset.UtcNow), owner.Id, null, actor.Id);
        var storage = new AzureStateStorage("westeurope", "tfstate-rg", "acmetfstate", "tfstate");
        var subscription = ExecutionTarget.Register(
            QualifiedName.Default("azure-prod"), new AzureSubscriptionConnection("1e2f3a4b-5c6d-4f5b-9c7d-8f2c6b1e3d4a"), principal,
            [owner.Id], owner.Id, null, null, stateStore: storage, actor.Id);
        var located = ExecutionTarget.Register(
            QualifiedName.Default("azure-test"), new AzureSubscriptionConnection("3e2f3a4b-5c6d-4f5b-9c7d-8f2c6b1e3d4a"), principal,
            [owner.Id], owner.Id, null, null, stateStore: new AzureStateStorage("swedencentral"), actor.Id);
        var unnamed = ExecutionTarget.Register(
            QualifiedName.Default("azure-dev"), new AzureSubscriptionConnection("2e2f3a4b-5c6d-4f5b-9c7d-8f2c6b1e3d4a"), principal,
            [owner.Id], owner.Id, null, null, stateStore: null, actor.Id);
        _database.Context.Credentials.Add(principal);
        _database.Context.ExecutionTargets.AddRange(subscription, located, unnamed);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.ExecutionTargets.OfType<AzureSubscriptionTarget>().ToDictionaryAsync(target => target.Id);

        Assert.AreEqual(storage, stored[subscription.Id].StateStorage);
        Assert.AreEqual(new AzureStateStorage("swedencentral"), stored[located.Id].StateStorage);
        Assert.IsNull(stored[unnamed.Id].StateStorage);
    }

    // Why: a project's state bucket lives only in its two columns, the name often empty. Read back without its name, a
    // level would be sent to a bucket made anew; read back as absent when only its location is said, state in Cloud
    // Storage would be refused there.
    [TestMethod]
    public async Task ExecutionTarget_AProjectsStateBucket_IsReadBackAsItWasWritten()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var ambient = Credential.Register(QualifiedName.Default("gcp-worker"), new GcpAmbientIdentity(), null, owner.Id, null, actor.Id);
        var named = ExecutionTarget.Register(
            QualifiedName.Default("gcp-prod"), new GcpProjectConnection("acme-prod"), ambient,
            [owner.Id], owner.Id, null, null, stateStore: new GcsStateBucket("EU", "acme-tfstate"), actor.Id);
        var located = ExecutionTarget.Register(
            QualifiedName.Default("gcp-test"), new GcpProjectConnection("acme-test"), ambient,
            [owner.Id], owner.Id, null, null, stateStore: new GcsStateBucket("europe-west1"), actor.Id);
        var unsaid = ExecutionTarget.Register(
            QualifiedName.Default("gcp-dev"), new GcpProjectConnection("acme-dev"), ambient,
            [owner.Id], owner.Id, null, null, stateStore: null, actor.Id);
        _database.Context.Credentials.Add(ambient);
        _database.Context.ExecutionTargets.AddRange(named, located, unsaid);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.ExecutionTargets.OfType<GcpProjectTarget>().ToDictionaryAsync(target => target.Id);

        Assert.AreEqual(new GcsStateBucket("EU", "acme-tfstate"), stored[named.Id].StateBucket);
        Assert.AreEqual(new GcsStateBucket("EUROPE-WEST1"), stored[located.Id].StateBucket);
        Assert.IsNull(stored[unsaid.Id].StateBucket);
    }

    // Why: each type of credential keeps its identity in columns of its own type, several shared with another type.
    // A column mapped to the wrong field, or shared where it should not be, would read back another credential's.
    [TestMethod]
    public async Task EveryTypeOfCredential_IsReadBackAsItWasWritten()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        // Whole seconds: SQLite keeps a timestamp to the millisecond.
        var rotatedAt = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var written = Enum.GetValues<CredentialType>()
            .Select(type => Credential.Register(
                QualifiedName.In("platform", type.ToString().ToLowerInvariant()), SampleIdentity(type),
                SampleIdentity(type).HoldsSecret ? new ProtectedSecret("ciphertext", "test", rotatedAt) : null,
                owner.Id, null, actor.Id))
            .ToList();
        _database.Context.Credentials.AddRange(written);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.Credentials.ToDictionaryAsync(credential => credential.Id);

        foreach (var credential in written)
        {
            Assert.AreEqual(credential.GetType(), stored[credential.Id].GetType());
            Assert.AreEqual(credential.Identity, stored[credential.Id].Identity, $"{credential.Type}'s identity");
            Assert.AreEqual(credential.Origin, stored[credential.Id].Origin, $"{credential.Type}'s origin");
        }
    }

    // Why: the key before a rotation is signed with beside the new one for a day; read back without its time, or its
    // time without it, an endpoint mid-change would refuse what arrives.
    [TestMethod]
    public async Task ASigningKeysRetiringKey_IsReadBackAsItWasWritten()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var first = new ProtectedSecret("first", "test", DateTimeOffset.FromUnixTimeSeconds(1_700_000_000));
        var key = SigningKeyCredential.Generate(QualifiedName.In("webhooks", "signing-key"), first, owner.Id, null, actor.Id);
        var at = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        key.Rotate(new ProtectedSecret("second", "test", at), at, actor.Id);
        _database.Context.Credentials.Add(key);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = (SigningKeyCredential)await reading.Credentials.SingleAsync(credential => credential.Id == key.Id);

        Assert.AreEqual(new RetiringKey(first, at + SigningKeyCredential.Overlap), stored.Retiring);
        Assert.AreEqual("second", Assert.IsInstanceOfType<PortalOrigin>(stored.Origin).Secret!.Ciphertext);
    }

    private static CredentialIdentity SampleIdentity(CredentialType type) => CredentialIdentity.For(
        type,
        username: "lembos",
        appId: "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d",
        hostKeyFingerprint: "SHA256:abc",
        tenantId: "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d",
        roleArn: "arn:aws-us-gov:iam::123456789012:role/deployer",
        externalId: "acme",
        clientCertificate: "-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----",
        url: type == CredentialType.SmtpRelay ? "smtp://mail.example.test:587" : "https://acme.okta.com",
        host: "github.com",
        emulatorUrl: "https://floci.example.test:4566",
        serverUrl: "https://k8s.example.test:6443",
        certificateAuthority: "Q0E=",
        security: "StartTls",
        cloud: type switch
        {
            CredentialType.AwsRole => null,
            // A sovereign universe, so the column is written with something other than its default.
            CredentialType.GcpServiceAccountKey or CredentialType.GcpImpersonation or CredentialType.GcpAmbient => "apis-tpczero.goog",
            _ => "aws-cn"
        },
        serviceAccount: "deploy@acme-sandbox.iam.gserviceaccount.com");

    // Why: a cluster's namespace and the namespace of the target's own name are both "namespace". Stored in one column,
    // writing either would silently move the other.
    [TestMethod]
    public async Task ExecutionTarget_AClustersNamespace_IsStoredApartFromItsName()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var token = TestData.TargetCredential(owner.Id, actor.Id, ExecutionTargetType.KubernetesCluster, "kube-token");
        var target = ExecutionTarget.Register(
            QualifiedName.In("platform", "shared-cluster"),
            new KubernetesClusterConnection("https://k8s.example.test:6443", "Q0E=", "orders"), token,
            [owner.Id], owner.Id, null, null, null, actor.Id);
        _database.Context.Credentials.Add(token);
        _database.Context.ExecutionTargets.Add(target);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = (KubernetesClusterTarget)await reading.ExecutionTargets.SingleAsync(candidate => candidate.Id == target.Id);

        Assert.AreEqual("platform", stored.Name.Namespace);
        Assert.AreEqual("orders", stored.Connection.Namespace);
    }

    // Why: a generated cluster is reached by exchange against its parent's emulator, and that endpoint and the EKS
    // cluster it mints a token for live only in this column.
    [TestMethod]
    public async Task ExecutionTarget_AGeneratedClustersConnection_RoundTrips()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var account = TestData.ExecutionTarget(owner.Id, actor.Id);
        var cluster = ExecutionTarget.Generate(
            QualifiedName.Default("prod-kubernetes"),
            CredentialMethod.EksIamTokenExchange,
            new KubernetesClusterConnection(
                "https://cluster.example", "Q0E=", "orders", account.Connection.EmulatorUrl,
                new EksCluster("prod", "eu-north-1")),
            account,
            EntityRef.To("environment", Guid.CreateVersion7()),
            Guid.CreateVersion7(),
            "eu-north",
            owner.Id,
            null,
            actor.Id);
        _database.Context.ExecutionTargets.AddRange(account, cluster);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var stored = await reading.ExecutionTargets.SingleAsync(candidate => candidate.Id == cluster.Id);

        Assert.AreEqual(cluster.Connection, stored.Connection);
        Assert.AreEqual(account.Connection.EmulatorUrl, stored.Connection.EmulatorUrl);
        Assert.AreEqual(cluster.Generated, stored.Generated);
        Assert.IsNull(stored.Registered);
    }

    // Why: draining is the step that makes decommissioning safe. A target that stopped accepting work
    // without a distinct state would be indistinguishable from one that is gone.
    [TestMethod]
    public async Task ExecutionTargetRepository_GetByStatus_SeparatesDrainingFromActive()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var active = TestData.ExecutionTarget(owner.Id, actor.Id, "eu-west-1-prod");
        var draining = TestData.ExecutionTarget(owner.Id, actor.Id, "eu-west-1-old");
        draining.SetDrainingStatus("replaced by eu-west-1-prod", actor.Id);
        _database.Context.ExecutionTargets.AddRange(active, draining);
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new ExecutionTargetRepository(reading);

        Assert.AreEqual(active.Id, (await repository.GetByStatusAsync(
            ExecutionTargetStatus.Active)).Single().Id);
        Assert.AreEqual(draining.Id, (await repository.GetByStatusAsync(
            ExecutionTargetStatus.Draining)).Single().Id);
        Assert.IsFalse(draining.IsAcceptingWork);
    }

    [TestMethod]
    public async Task ExecutionTargetRepository_GetByName_ParsesTheQualifiedName()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.ExecutionTargets.Add(TestData.ExecutionTarget(owner.Id, actor.Id, "eu-west-1-prod"));
        await _database.Context.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var repository = new ExecutionTargetRepository(reading);

        Assert.IsNotNull(await repository.GetByNameAsync("default/eu-west-1-prod"));
        Assert.IsNotNull(await repository.GetByNameAsync("eu-west-1-prod"));
        Assert.IsNull(await repository.GetByNameAsync("other/eu-west-1-prod"));
        // An unparseable name is not a match rather than an exception: a bad query string is a miss.
        Assert.IsNull(await repository.GetByNameAsync("Not A Valid Name!"));
    }
}
