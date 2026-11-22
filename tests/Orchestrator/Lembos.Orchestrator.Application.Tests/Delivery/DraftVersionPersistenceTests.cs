using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Microsoft.EntityFrameworkCore;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// Discarding a draft is the one operation in the version machine that <b>removes</b> a row, and the
/// aggregate tests cannot tell whether the store agrees.
/// <para>
/// Every version collection is mapped <c>HasMany().WithOne()</c> over a required, non-nullable
/// <c>OwnerEntityId</c> with <c>DeleteBehavior.Cascade</c>, so taking a version out of a loaded
/// collection should be an orphan the provider deletes rather than a row it tries to detach by
/// nulling a key it cannot null. These tests are what says so — in memory the whole question is
/// invisible, and the failure would be a tag that stays reserved with no visible version holding it.
/// </para>
/// </summary>
[TestClass]
public class DraftVersionPersistenceTests
{
    private OrchestratorDatabase _database = null!;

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

    private static Environment AnEnvironment(Guid ownerId, Guid actorId) =>
        new(QualifiedName.In("payments", "staging"), EnvironmentType.Dedicated,
            EnvironmentStage.Staging, ownerId, null, actorId);

    // Why: everything a slot declares has to survive a round trip, and three of its six fields did not.
    // A slot is stored as JSON in one column, and the record it is written through named only the three
    // fields the detail page rendered — so a version that placed a slot in another account, or gave it a
    // substrate of its own, was accepted by the domain, written without them, and read back as a slot that
    // had never named either.
    //
    // Nothing failed. The publish succeeded, the page showed a slot, and the version simply meant less
    // than what was published — which is the reason this test asserts the whole slot rather than the
    // field that prompted it.
    [TestMethod]
    public async Task ASlotRoundTripsEverythingItDeclares()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = AnEnvironment(owner.Id, actor.Id);

        var elsewhere = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

        var declared = new SlotDefinition(
            "eu-north",
            [SlotDimension.Parse("region=eu-north-1"), SlotDimension.Parse("country=se")],
            [new EnvironmentOutput("tier", "\"large\"")],
            targets: [new EnvironmentTarget(elsewhere, ExecutionTargetType.AwsAccount)],
            inputValues: [InputValue.Literal("namespace", "\"checkout\"")],
            dependsOn: ["eu-west"]);

        // A blueprint to read the slot's values; without one the version refuses them.
        environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget),
            // Without this the domain refuses a slot naming an account of its own, which is the point of
            // the flag — spreading one environment across accounts is something an author turns on.
            requiredCapabilities: null, allowsCrossTargetSlots: true,
            slots: [new SlotDefinition("eu-west", null), declared], declaredOutputs: null, inputValues: null,
            description: null, publishedByUserId: actor.Id);

        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var stored = await new EnvironmentRepository(reading).GetAsync(environment.Id);

        // Then
        var slot = stored!.EffectiveVersion!.Slots.Single(slot => slot.Name == "eu-north");

        Assert.AreEqual(elsewhere, slot.Targets.Single().TargetRef);
        Assert.AreSequenceEqual(["eu-west"], [.. slot.DependsOn]);
        Assert.AreEqual("namespace", slot.InputValues.Single().Name);
        Assert.AreEqual(new LiteralExpression("\"checkout\""), slot.InputValues.Single().Expression);

        // And the fields that always survived, so a fix to the three above cannot quietly cost the rest.
        Assert.AreEqual(declared, slot);
    }

    // Why: a version's targets and a realisation's binding are JSON read back through the entry's constructor; a key or
    // a region lost on the way would point a run at another account than the one published — and the drain list is
    // read out of that JSON, so a binding it cannot find would never be drained.
    [TestMethod]
    public async Task TheTargetsAVersionNamesAndASlotIsBoundTo_RoundTrip()
    {
        // Given
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = AnEnvironment(owner.Id, actor.Id);
        var dns = new EnvironmentTarget(
            EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7()), ExecutionTargetType.AwsAccount,
            "dns", "us-east-1");

        var version = environment.PublishNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), [Hosting.Entry(ATarget), dns], null, false, null, null, null, null, actor.Id);
        var instance = new SlotInstance(
            environment.ToRef(), version.Slots.Single().Name, EnvironmentDesiredState.For(version, version.Slots.Single()),
            owner.Id, actor.Id);
        instance.BindTargets(version.EffectiveTargetsFor(version.Slots.Single()), actor.Id);

        _database.Context.Environments.Add(environment);
        _database.Context.SlotInstances.Add(instance);
        await _database.Context.SaveChangesAsync();

        // When
        await using var reading = _database.NewContext();
        var stored = (await new EnvironmentRepository(reading).GetAsync(environment.Id))!.EffectiveVersion!;
        var bound = await reading.SlotInstances.SingleAsync(candidate => candidate.Id == instance.Id);

        // Then
        Assert.AreEqual(ATarget, stored.Targets.Single(target => target.Alias is null).TargetRef);
        Assert.AreEqual(dns, stored.Targets.Single(target => target.Alias == "dns"));
        Assert.AreSequenceEqual(["aws", "aws.dns"], [.. bound.Targets.Select(target => target.Key.ToString())]);
        Assert.AreEqual(instance.Id, (await new EnvironmentInstanceRepository(reading).GetBoundToTargetAsync(dns.TargetRef.Id)).Single().Id);
    }

    // Why: the claim the whole discard design rests on. If the provider orphaned the row instead of
    // deleting it, the tag would stay taken and re-drafting under it would fail — the exact cost
    // discard exists to avoid.
    [TestMethod]
    public async Task DiscardingADraft_DeletesTheRowAndFreesTheTagInTheStore()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = AnEnvironment(owner.Id, actor.Id);
        var draft = environment.DraftNewVersion(
            "1.4.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false, null,
            [new EnvironmentOutput("baseDomain", "\"staging.example.com\"")],
            null, null, actor.Id);

        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();
        var discardedId = draft.Id;

        // When: the draft is discarded through the aggregate, on a tracked graph, as the handler does
        environment.DiscardDraftVersion(discardedId, actor.Id);
        _database.Context.Environments.Update(environment);
        await _database.Context.SaveChangesAsync();

        // Then: the row is gone, not orphaned
        await using var reading = _database.NewContext();
        var stored = await reading.Environments
            .Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == environment.Id);

        Assert.IsEmpty(stored.Versions);

        // And the tag is genuinely free, which is the whole reason this is removal and not withdrawal
        stored.DraftNewVersion(
            "1.4.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false, null, null, null, null, actor.Id);
        reading.Environments.Update(stored);
        await reading.SaveChangesAsync();

        await using var rereading = _database.NewContext();
        var reused = await rereading.Environments
            .Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == environment.Id);

        Assert.HasCount(1, reused.Versions);
        Assert.AreEqual("1.4.0", reused.Versions.Single().VersionTag);
        Assert.AreNotEqual(discardedId, reused.Versions.Single().Id);
    }

    // Why: a section edit writes over a stored draft rather than adding a row, which is the difference
    // between one version in the history and a trail of abandoned tags. Round-tripped because the
    // slots and outputs are separately mapped and an edit that only half-persisted would look
    // fine on the aggregate and wrong in the store.
    [TestMethod]
    public async Task AmendingADraft_ReplacesItsStoredContentWithoutAddingARow()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        var environment = AnEnvironment(owner.Id, actor.Id);
        var draft = environment.DraftNewVersion(
            "1.0.0", EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), Hosting.On(ATarget), null, false, null,
            [new EnvironmentOutput("baseDomain", "\"old.example.com\"")],
            null, null, actor.Id);

        _database.Context.Environments.Add(environment);
        await _database.Context.SaveChangesAsync();

        // When
        environment.SetDraftSlot(draft.Id, null, new SlotDefinition("de", [SlotDimension.Of("country", "DE")]), actor.Id);
        environment.SetDraftOutput(draft.Id, new EnvironmentOutput("baseDomain", "\"new.example.com\""), actor.Id);
        environment.UpdateDraftNotes(draft.Id, "narrowed", actor.Id);

        _database.Context.Environments.Update(environment);
        await _database.Context.SaveChangesAsync();

        // Then
        await using var reading = _database.NewContext();
        var stored = await reading.Environments
            .Include(candidate => candidate.Versions)
            .SingleAsync(candidate => candidate.Id == environment.Id);

        var version = stored.Versions.Single();
        Assert.AreEqual(draft.Id, version.Id);
        Assert.AreEqual("1.0.0", version.VersionTag);
        Assert.AreEqual("\"new.example.com\"", version.FindOutput("baseDomain")!.Json);
        Assert.AreEqual("de", version.Slots.Single().Name);
        Assert.AreEqual("narrowed", version.Description);
    }
}
