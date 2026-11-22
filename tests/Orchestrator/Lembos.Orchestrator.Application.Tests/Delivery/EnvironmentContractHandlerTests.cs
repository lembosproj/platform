using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// The environment contract where other aggregates are needed to hold it: a draft's reads against the landing
/// zones it names, an environment version against what its landing zone leaves it to declare, and a lookup that
/// falls back to what a renamed output became (ADR014).
/// </summary>
[TestClass]
public class EnvironmentContractHandlerTests
{
    private OrchestratorDatabase _database = null!;

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    private sealed record Seeded(
        Guid ActorId,
        Guid OwnerId,
        EnvironmentBlueprint Zone,
        EnvironmentBlueprintVersion ZoneVersion,
        Blueprint Web,
        BlueprintVersion Draft);

    /// <summary>
    /// A landing zone publishing <c>cluster_name</c>, leaving <c>tier</c> to each environment and requiring a
    /// <c>region</c> of every slot, and a draft component.
    /// </summary>
    private async Task<Seeded> SeedAsync()
    {
        var context = _database.Context;
        var (actor, owner) = TestData.SeedPrincipals(context);

        var zone = TestData.EnvironmentBlueprint(owner.Id, actor.Id);
        var zoneVersion = zone.PublishNewVersion(
            "1.0.0", TestData.Source(), null, null,
            [
                new OutputDeclaration("cluster_name", """{"type":"string"}"""),
                new OutputDeclaration("tier", Source: new DeclaredOutput(sensitive: false))
            ],
            null, null, actor.Id,
            dimensions: [new DimensionDefinition("region")]);

        var web = TestData.Blueprint(owner.Id, actor.Id);
        var draft = web.DraftNewVersion("1.0.0", copyFrom: null, description: null, createdByUserId: actor.Id);

        context.Blueprints.AddRange(zone, web);
        await context.SaveChangesAsync();

        return new Seeded(actor.Id, owner.Id, zone, zoneVersion, web, draft);
    }

    private async Task RunOnZoneAsync(Seeded seeded, params Guid[] ids)
    {
        await using var writing = _database.NewContext();

        await new SetBlueprintDraftRunsOnCommandHandler(
                new BlueprintRepository(writing), new TestPrincipal(seeded.ActorId), new TestOwnershipGuard())
            .Handle(new SetBlueprintDraftRunsOnCommand(seeded.Web.Id, seeded.Draft.Id, ids), CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    // An environment output under its scope's member; every other name these tests read is the context's.
    private static ValueReferenceInput Read(string written) =>
        written.StartsWith("environment.outputs.", StringComparison.Ordinal)
            ? new ValueReferenceInput(EnvironmentOutput: written["environment.outputs.".Length..])
            : new ValueReferenceInput(Context: written);

    private async Task AddInputAsync(Seeded seeded, string name, string reference)
    {
        await using var writing = _database.NewContext();

        await new AddInputDefinitionCommandHandler(
                new BlueprintRepository(writing), new TestPrincipal(seeded.ActorId), new TestOwnershipGuard())
            .Handle(
                new AddInputDefinitionCommand(
                    seeded.Web.Id, seeded.Draft.Id, Level: null, name,
                    Bindings: [new InputBindingInput(string.Empty, Expression: new ValueExpressionInput(Reference: Read(reference)))]),
                CancellationToken.None);

        await writing.SaveChangesAsync();
    }

    // Why: the failure the contract moves earlier — a name no environment publishes, found by a run in front of
    // whoever deploys next rather than by the author writing it.
    [TestMethod]
    public async Task ADraftNamingItsLandingZone_IsRefusedANameTheZoneDoesNotPublish()
    {
        // Given
        var seeded = await SeedAsync();
        await RunOnZoneAsync(seeded, seeded.Zone.Id);

        // When
        await AddInputAsync(seeded, "cluster", "environment.outputs.cluster_name");
        await AddInputAsync(seeded, "tier", "environment.outputs.tier");
        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() =>
            AddInputAsync(seeded, "domain", "environment.outputs.ingress_domain"));

        // Then
        Assert.Contains("environment.outputs.ingress_domain", error.Message);
    }

    // Why: a landing zone may drop a name after a draft read it. Publishing asks again, and the draft's readiness has
    // to say it first, under the section the read is in — not only once Publish is pressed.
    [TestMethod]
    public async Task AReadTheLandingZoneNoLongerPublishes_IsBlockedInTheDraftsReadiness()
    {
        // Given
        var seeded = await SeedAsync();
        await RunOnZoneAsync(seeded, seeded.Zone.Id);
        await AddInputAsync(seeded, "cluster", "environment.outputs.cluster_name");

        await using (var writing = _database.NewContext())
        {
            var zone = (EnvironmentBlueprint)(await new BlueprintRepository(writing).GetAsync(seeded.Zone.Id))!;
            zone.PublishNewVersion(
                "2.0.0", TestData.Source(), null, null, [new OutputDeclaration("tier", Source: new DeclaredOutput(sensitive: false))],
                null, null, seeded.ActorId, dimensions: [new DimensionDefinition("region")]);
            await writing.SaveChangesAsync();
        }

        // When
        await using var reading = _database.NewContext();
        var readiness = await new GetBlueprintVersionReadinessQueryHandler(new BlueprintRepository(reading))
            .Handle(new GetBlueprintVersionReadinessQuery(seeded.Draft.Id), CancellationToken.None);

        // Then
        var inputs = readiness!.Single(section => section.Section == BlueprintSections.Inputs);
        Assert.AreEqual(ReadinessState.Blocked, inputs.State);
        Assert.Contains("cluster_name", inputs.Note);
    }

    // Why: an output is a name each environment defines. With no landing zone named nothing promises it, and an
    // environment without it would leave the value to the module's default, silently.
    [TestMethod]
    public async Task ADraftNamingNoLandingZone_ReadsNoEnvironmentOutputOrDimension()
    {
        // Given
        var seeded = await SeedAsync();

        // When
        var output = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() =>
            AddInputAsync(seeded, "cluster", "environment.outputs.cluster_name"));
        var dimension = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() =>
            AddInputAsync(seeded, "region", "environment.slot.dimensions.region"));

        // Then
        Assert.Contains("names no environment blueprint it runs on", output.Message);
        Assert.Contains("names no environment blueprint it runs on", dimension.Message);
    }

    // Why: changing the set must not leave a saved draft reading what nothing it runs on promises.
    [TestMethod]
    public async Task ClearingTheLandingZones_IsRefusedWhileTheDraftReadsWhatTheyPromise()
    {
        // Given
        var seeded = await SeedAsync();
        await RunOnZoneAsync(seeded, seeded.Zone.Id);
        await AddInputAsync(seeded, "cluster", "environment.outputs.cluster_name");

        // When / Then
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RunOnZoneAsync(seeded));
        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => RunOnZoneAsync(seeded, seeded.Web.Id));
    }

    // Why: a slot's dimensions are named per environment version; only one the landing zone requires of every slot
    // is there wherever the version can land.
    [TestMethod]
    public async Task ADraftNamingItsLandingZone_ReadsOnlyTheDimensionsItRequires()
    {
        // Given
        var seeded = await SeedAsync();
        await RunOnZoneAsync(seeded, seeded.Zone.Id);

        // When
        await AddInputAsync(seeded, "region", "environment.slot.dimensions.region");
        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() =>
            AddInputAsync(seeded, "country", "environment.slot.dimensions.country"));

        // Then
        Assert.Contains("environment.slot.dimensions.country", error.Message);
        Assert.Contains("region", error.Message);
    }

    // Why: a draft command for what only an environment blueprint does names its draft by id, so it can reach a
    // component's. Refused there in words that say why, rather than by a failed cast or a write that lands nowhere.
    [TestMethod]
    public async Task WhatOnlyAnEnvironmentBlueprintDoes_IsRefusedOnAComponentsDraft_SayingWhy()
    {
        // Given
        var seeded = await SeedAsync();
        await using var writing = _database.NewContext();
        var repository = new BlueprintRepository(writing);
        var principal = new TestPrincipal(seeded.ActorId);
        var ownership = new TestOwnershipGuard();

        // When
        var composition = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() =>
            new UpdateBlueprintDraftCompositionCommandHandler(repository, principal, ownership)
                .Handle(new UpdateBlueprintDraftCompositionCommand(seeded.Web.Id, seeded.Draft.Id, KeepSlotLevel: true), CancellationToken.None)
                .AsTask());
        var fallback = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() =>
            new SetOutputFallbackCommandHandler(repository, principal, ownership)
                .Handle(new SetOutputFallbackCommand(seeded.Web.Id, seeded.Draft.Id, "old", "\"x\""), CancellationToken.None)
                .AsTask());
        var dimension = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() =>
            new SetBlueprintDraftDimensionCommandHandler(repository, principal, ownership)
                .Handle(new SetBlueprintDraftDimensionCommand(seeded.Web.Id, seeded.Draft.Id, "region"), CancellationToken.None)
                .AsTask());

        // Then
        foreach (var refusal in new[] { composition, fallback, dimension })
            Assert.StartsWith($"'{seeded.Web.Name}' is a Component blueprint. Only an environment blueprint ", refusal.Message);

        Assert.Contains("builds a slot level at each slot, or generates execution targets", composition.Message);
        Assert.Contains("across a rename with output fallbacks", fallback.Message);
        Assert.Contains("requires dimensions of its slots", dimension.Message);
    }

    // Why: a landing zone that leaves a name to each environment promises it to everything designed against it,
    // and an environment version that does not declare it breaks that promise everywhere it is placed.
    [TestMethod]
    public async Task AnEnvironmentVersion_MustDeclareWhatItsLandingZoneLeavesToIt()
    {
        // Given
        var seeded = await SeedAsync();
        var target = TestData.ExecutionTarget(seeded.OwnerId, seeded.ActorId);
        var environment = new DeliveryEnvironment(
            QualifiedName.Default("prod"), EnvironmentType.Dedicated, EnvironmentStage.Production,
            seeded.OwnerId, null, seeded.ActorId);
        _database.Context.ExecutionTargets.Add(target);
        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        async Task<Guid> PublishAsync(string tag, IReadOnlyList<EnvironmentOutputDto>? declared)
        {
            await using var writing = _database.NewContext();
            return await new PublishEnvironmentVersionCommandHandler(
                    new EnvironmentRepository(writing),
                    new WorkloadInstanceRepository(writing),
                    new EnvironmentInstanceRepository(writing),
                    new BlueprintRepository(writing),
                    new ExecutionTargetRepository(writing),
                    new TestPrincipal(seeded.ActorId),
                    new TestOwnershipGuard())
                .Handle(
                    new PublishEnvironmentVersionCommand(
                        environment.Id, tag, [new TargetEntryDto(target.Id)], seeded.ZoneVersion.Id,
                        Slots: [new SlotDefinitionInput("default", [new SlotDimensionDto("region", "eu-west-1")])],
                        DeclaredOutputs: declared),
                    CancellationToken.None);
        }

        // When
        var error = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => PublishAsync("1.0.0", null));
        var published = await PublishAsync("1.0.1", [new EnvironmentOutputDto("tier", "\"small\"")]);

        // Then
        Assert.Contains("'tier'", error.Message);
        Assert.AreNotEqual(Guid.Empty, published);
    }

    // Why: what lets a landing zone rename an output before the catalogue is released again — a reader of the old
    // name resolves the new one's value, and only where nothing else answers the old name.
    [TestMethod]
    public void AFallback_AnswersARenamedOutput_OnlyWhereNothingElseDoes()
    {
        // Given
        var zone = new EnvironmentBlueprint(
            QualifiedName.Default("landing-zone"), BlueprintToolType.Terraform, Guid.CreateVersion7(), null, null);
        var zoneVersion = zone.DraftNewVersion(
            "2.0.0", TestData.Source(), null, null, null,
            outputs: [new OutputDeclaration("ingress_class")]);
        zone.SetDraftOutputFallback(zoneVersion.Id, "ingressClassName", "outputs.ingress_class", null);
        zone.SetDraftOutputFallback(zoneVersion.Id, "tier", "\"small\"", null);

        var environment = new DeliveryEnvironment(
            QualifiedName.Default("prod"), EnvironmentType.Dedicated, EnvironmentStage.Production,
            Guid.CreateVersion7(), null, null);
        var version = environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, zoneVersion.Id),
            Hosting.On(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7())), null, false, null,
            [new EnvironmentOutput("tier", "\"large\"")], null, null, null);

        var instance = new SlotInstance(
            environment.ToRef(), version.Slots.Single().Name,
            EnvironmentDesiredState.For(version, version.Slots.Single()), Guid.CreateVersion7(), null);
        instance.RecordRealizationOutputs([new EnvironmentOutput("ingress_class", "\"alb\"")], null);

        // When
        var context = ResolutionContexts.For(
            null, environment, version, instance.SlotName, instance, null, null, null, zoneVersion);

        // Then
        Assert.AreEqual("\"alb\"", context.EnvironmentOutputs["ingressClassName"]);
        Assert.AreEqual("\"large\"", context.EnvironmentOutputs["tier"]);
    }
}
