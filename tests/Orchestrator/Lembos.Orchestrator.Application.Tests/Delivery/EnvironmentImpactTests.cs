using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

/// <summary>
/// What publishing a draft would change, worked out from the declarations alone.
/// <para>
/// The point of these is the class of mistake a Terraform plan reports too late and too quietly. A plan
/// runs per slot, minutes after the decision, against a landing zone that has already been rebuilt — so a
/// slot silently dropped, an output nothing produces any more, or a dimension forking a cluster in two all
/// reach the author as somebody else's failure next week. This answers the same questions before the
/// publish, from the database, in milliseconds.
/// </para>
/// </summary>
[TestClass]
public class EnvironmentImpactTests
{
    private OrchestratorDatabase _database = null!;

    private static readonly EntityRef ATarget =
        EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    private static readonly EntityRef AnotherTarget =
        EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    private static readonly EntityRef ABlueprintVersion =
        EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, Guid.CreateVersion7());

    private static readonly EntityRef AnotherBlueprintVersion =
        EntityRef.To(InstanceSpecVersion.BlueprintVersionRefType, Guid.CreateVersion7());

    [TestInitialize]
    public void Setup() => _database = new OrchestratorDatabase();

    [TestCleanup]
    public void Cleanup() => _database.Dispose();

    // Why: a slot is removed in two acts — drained, then dropped once empty — and the publish refuses
    // the shortcut. The review says so first, as a blocker, rather than letting the author find out on
    // the publish button.
    [TestMethod]
    public async Task DroppingASlotThatIsNotDraining_IsABlocker()
    {
        var (environmentId, draftId) = await SeedAsync(
            published: ["eu-west", "eu-north"],
            realised: ["eu-west", "eu-north"],
            drafted: ["eu-west"]);

        var impact = await AnalyseAsync(environmentId, draftId);

        Assert.AreEqual(
            LevelConsequence.Dropped, impact.Slots.Single(slot => slot.SlotName == "eu-north").Consequence);

        var finding = impact.Findings.Single(f => f.Severity == ImpactSeverity.Blocking
                                                  && f.Headline.Contains("eu-north", StringComparison.Ordinal));
        Assert.AreEqual("slots", finding.Area);
    }

    // Why: once a slot is drained and nothing stands in it, dropping it is the ordinary end of a drain and
    // nothing to warn about.
    [TestMethod]
    public async Task DroppingADrainedEmptySlot_IsNotABlocker()
    {
        var (environmentId, draftId) = await SeedAsync(
            published: ["eu-west", "eu-north"],
            realised: ["eu-west", "eu-north"],
            drafted: ["eu-west"],
            draining: ["eu-north"]);

        var impact = await AnalyseAsync(environmentId, draftId);

        Assert.AreEqual(
            LevelConsequence.Dropped, impact.Slots.Single(slot => slot.SlotName == "eu-north").Consequence);
        Assert.DoesNotContain(f => f.Severity == ImpactSeverity.Blocking, impact.Findings);
    }

    // Why: reordering slots rebuilds nothing, so it must not read as a reconfiguration — that would tell the reader
    // to expect drift on every slot the next run touches.
    [TestMethod]
    public async Task AChangeOfOrderOnly_IsRestatedRatherThanReconfigured()
    {
        var (environmentId, draftId) = await SeedAsync(
            published: ["eu-west", "eu-north"],
            realised: ["eu-west", "eu-north"],
            drafted: ["eu-west", "eu-north"],
            draftAfterFirst: ["eu-north"]);

        var impact = await AnalyseAsync(environmentId, draftId);

        Assert.AreEqual(
            LevelConsequence.Reordered, impact.Slots.Single(slot => slot.SlotName == "eu-north").Consequence);
        Assert.DoesNotContain(f => f.Severity != ImpactSeverity.Note
                                                && f.Headline.Contains("eu-north", StringComparison.Ordinal), impact.Findings);
    }

    // Why: what happens to a level is its row's to say. A warning per change repeated each row and drowned the warnings
    // that need acting on; the foundation's row names what changes, so its values are not a warning of their own.
    [TestMethod]
    public async Task WhatChangesAtALevel_IsItsRowsToSay_NotAWarningOfItsOwn()
    {
        await using var writing = _database.NewContext();
        var environments = new EnvironmentRepository(writing);

        var (environment, actor) = NewEnvironment();

        environment.PublishNewVersion(
            "1.0", ABlueprintVersion, Hosting.On(ATarget), null, false,
            [Slot("eu-west", ("region", "eu-west-1"))], null, null, null, actor);
        var draft = environment.DraftNewVersion(
            "2.0", ABlueprintVersion, Hosting.On(ATarget), null, false,
            [Slot("eu-west", ("region", "eu-west-2")), Slot("eu-north", ("region", "eu-north-1"))],
            null, [InputValue.Literal("availability_zones", "[\"a\",\"b\"]")], null, actor);

        environments.Add(environment);
        await writing.SaveChangesAsync();

        var impact = await AnalyseAsync(environment.Id, draft.Id);

        Assert.AreEqual(LevelConsequence.Reconfigured, impact.Slots.Single(slot => slot.SlotName == "eu-west").Consequence);
        Assert.AreEqual(LevelConsequence.Created, impact.Slots.Single(slot => slot.SlotName == "eu-north").Consequence);
        Assert.AreEqual(LevelConsequence.Reconfigured, impact.Foundation.Consequence);
        Assert.Contains("'availability_zones' is set differently", impact.Foundation.Detail);
        // The fork into two landing zones is no row's to say, so it stays a warning.
        Assert.AreSequenceEqual(
            ["These slots resolve to 2 separate landing zones"], [.. impact.Findings.Select(finding => finding.Headline)]);
    }

    // Why: an unchanged slot has to be stated rather than omitted. A list of only the changes leaves the
    // reader counting names to work out what is safe.
    [TestMethod]
    public async Task ASlotDeclaredIdenticallyIsReportedAsUnchanged()
    {
        var (environmentId, draftId) = await SeedAsync(
            published: ["eu-west"],
            realised: ["eu-west"],
            drafted: ["eu-west"]);

        var impact = await AnalyseAsync(environmentId, draftId);

        Assert.AreEqual(
            LevelConsequence.Unchanged,
            impact.Slots.Single(slot => slot.SlotName == "eu-west").Consequence);
    }

    // Why: this is the mistake that costs money. Two slots meant to share a cluster, differing in one
    // character of one dimension, resolve to two landing zones — which nothing refuses and nobody notices
    // until the bill.
    [TestMethod]
    public async Task SlotsThatForkTheLandingZoneAreReported()
    {
        await using var writing = _database.NewContext();
        var environments = new EnvironmentRepository(writing);

        var (environment, actor) = NewEnvironment();

        var draft = environment.DraftNewVersion(
            "2.0", ABlueprintVersion, Hosting.On(ATarget), null, false,
            [
                Slot("blue", ("region", "eu-west-1")),
                Slot("green", ("region", "eu-west-l"))
            ],
            null, null, null, actor);

        environments.Add(environment);
        await writing.SaveChangesAsync();

        var impact = await AnalyseAsync(environment.Id, draft.Id);

        var finding = impact.Findings.Single(f =>
            f.Headline.Contains("landing zones", StringComparison.Ordinal));

        Assert.AreEqual(ImpactSeverity.Caution, finding.Severity);
        Assert.Contains("'blue'", finding.Detail);
        Assert.Contains("'green'", finding.Detail);
        Assert.IsFalse(finding.AlsoInForce, "Nothing is in force yet, so the fork is this version's.");
    }

    // Why: a warning the version in force holds too is no news of this publish. Said as loudly as a new one, it taught
    // a publisher to read past the warnings, including the one that is new.
    [TestMethod]
    public async Task AFindingTheVersionInForceHoldsToo_IsMarkedSo()
    {
        await using var writing = _database.NewContext();
        var environments = new EnvironmentRepository(writing);

        var (environment, actor) = NewEnvironment();
        SlotDefinition[] forked = [Slot("blue", ("region", "eu-west-1")), Slot("green", ("region", "eu-west-l"))];

        environment.PublishNewVersion("1.0", ABlueprintVersion, Hosting.On(ATarget), null, false, forked, null, null, null, actor);
        var draft = environment.DraftNewVersion(
            "2.0", ABlueprintVersion, Hosting.On(ATarget), null, false, forked, null, null, "notes", actor);

        environments.Add(environment);
        await writing.SaveChangesAsync();

        var impact = await AnalyseAsync(environment.Id, draft.Id);

        Assert.IsTrue(impact.Findings.Single(f => f.Headline.Contains("landing zones", StringComparison.Ordinal)).AlsoInForce);
    }

    // Why: state is keyed by the environment, not by the account. A run against a new target would read
    // state describing infrastructure that is not there and try to build every bit of it again — which is
    // the one change here that has to be a refusal rather than a warning.
    [TestMethod]
    public async Task MovingToADifferentExecutionTargetBlocks()
    {
        await using var writing = _database.NewContext();
        var environments = new EnvironmentRepository(writing);

        var (environment, actor) = NewEnvironment();
        environment.PublishNewVersion(
            "1.0", ABlueprintVersion, Hosting.On(ATarget), null, false, [Slot("eu-west")], null, null, null, actor);

        var draft = environment.DraftNewVersion(
            "2.0", ABlueprintVersion, Hosting.On(AnotherTarget), null, false, [Slot("eu-west")], null, null, null, actor);

        environments.Add(environment);
        await writing.SaveChangesAsync();

        var impact = await AnalyseAsync(environment.Id, draft.Id);

        Assert.Contains(f =>
            f is { Severity: ImpactSeverity.Blocking, Area: "hosting" }, impact.Findings);
    }

    // Why: a changed blueprint version rebuilds every slot at once, because they share one landing zone.
    // A caution rather than a refusal — it is the ordinary way an environment is upgraded.
    [TestMethod]
    public async Task ChangingTheBlueprintVersionCautions()
    {
        await using var writing = _database.NewContext();
        var environments = new EnvironmentRepository(writing);

        var (environment, actor) = NewEnvironment();
        environment.PublishNewVersion(
            "1.0", ABlueprintVersion, Hosting.On(ATarget), null, false, [Slot("eu-west")], null, null, null, actor);

        var draft = environment.DraftNewVersion(
            "2.0", AnotherBlueprintVersion, Hosting.On(ATarget), null, false, [Slot("eu-west")], null, null, null, actor);

        environments.Add(environment);
        await writing.SaveChangesAsync();

        var impact = await AnalyseAsync(environment.Id, draft.Id);

        Assert.Contains(f =>
            f is { Severity: ImpactSeverity.Caution, Area: "blueprint" }, impact.Findings);
    }

    // Why: an output that stops being published fails whoever deploys next, not whoever published — so the
    // publisher has to be told while they can still change their mind.
    [TestMethod]
    public async Task AnOutputThatStopsBeingPublishedIsReported()
    {
        await using var writing = _database.NewContext();
        var environments = new EnvironmentRepository(writing);

        var (environment, actor) = NewEnvironment();
        environment.PublishNewVersion(
            "1.0", ABlueprintVersion, Hosting.On(ATarget), null, false, [Slot("eu-west")],
            [new EnvironmentOutput("cluster_name", "\"seeded\"")], null, null, actor);

        var draft = environment.DraftNewVersion(
            "2.0", ABlueprintVersion, Hosting.On(ATarget), null, false, [Slot("eu-west")], null, null, null, actor);

        environments.Add(environment);
        await writing.SaveChangesAsync();

        var impact = await AnalyseAsync(environment.Id, draft.Id);

        var finding = impact.Findings.Single(f => f.Area == "outputs");
        Assert.AreEqual(ImpactSeverity.Caution, finding.Severity);
        Assert.Contains("cluster_name", finding.Headline);
    }

    // Why: every version builds on a foundation, so the review always has a foundation row. A first version that left
    // it out would hide that publishing it builds the foundation for the first time.
    [TestMethod]
    public async Task TheFirstVersion_SaysItsFoundationIsBuiltForTheFirstTime()
    {
        await using var writing = _database.NewContext();
        var environments = new EnvironmentRepository(writing);

        var (environment, actor) = NewEnvironment();
        var draft = environment.DraftNewVersion(
            "1.0", ABlueprintVersion, Hosting.On(ATarget), null, false, [Slot("eu-west")], null, null, null, actor);

        environments.Add(environment);
        await writing.SaveChangesAsync();

        var impact = await AnalyseAsync(environment.Id, draft.Id);

        Assert.AreEqual(LevelConsequence.Created, impact.Foundation.Consequence);
        Assert.IsFalse(impact.Foundation.IsRealised);
    }

    // Why: the first version has nothing to difference against, and saying "everything changed" would be
    // both true and useless. It is a different fact and reads as one.
    [TestMethod]
    public async Task TheFirstVersionSaysThereIsNothingToCompareAgainst()
    {
        await using var writing = _database.NewContext();
        var environments = new EnvironmentRepository(writing);

        var (environment, actor) = NewEnvironment();
        var draft = environment.DraftNewVersion(
            "1.0", ABlueprintVersion, Hosting.On(ATarget), null, false, [Slot("eu-west")], null, null, null, actor);

        environments.Add(environment);
        await writing.SaveChangesAsync();

        var impact = await AnalyseAsync(environment.Id, draft.Id);

        Assert.IsNull(impact.ComparedToVersionTag);
        Assert.IsTrue(impact.HasChanges);
        Assert.AreEqual(LevelConsequence.Created,
            impact.Slots.Single(slot => slot.SlotName == "eu-west").Consequence);
    }

    // Why: HasChanges is read off the domain's own content hash rather than from a finding count, so a
    // republish of identical content says so plainly instead of listing nothing and leaving the reader to
    // infer it.
    [TestMethod]
    public async Task ADraftDeclaringExactlyWhatIsInForceHasNoChanges()
    {
        var (environmentId, draftId) = await SeedAsync(
            published: ["eu-west"],
            realised: ["eu-west"],
            drafted: ["eu-west"]);

        var impact = await AnalyseAsync(environmentId, draftId);

        Assert.IsFalse(impact.HasChanges);
    }

    // ── Fixtures ──

    /// <summary>
    /// An environment owned by a real group, because the owner is a foreign key.
    /// </summary>
    private (DeliveryEnvironment Environment, Guid Actor) NewEnvironment()
    {
        var (actor, owner) = TestData.SeedPrincipals(_database.Context);
        _database.Context.SaveChanges();

        return (
            new DeliveryEnvironment(
                QualifiedName.Default("prod"), EnvironmentType.Shared, EnvironmentStage.Production,
                owner.Id, "seeded", actor.Id),
            actor.Id);
    }

    private static SlotDefinition Slot(string name, params (string Key, string Value)[] dimensions) =>
        new(name,
            dimensions.Length == 0
                ? null
                : dimensions.Select(pair => new SlotDimension(pair.Key, pair.Value)),
            null, null, null);


    /// <summary>
    /// An environment with a version in force, some of its slots realised, and a draft to compare.
    /// </summary>
    private async Task<(Guid EnvironmentId, Guid DraftId)> SeedAsync(
        string[] published,
        string[] realised,
        string[] drafted,
        string[]? draining = null,
        string[]? draftAfterFirst = null)
    {
        await using var writing = _database.NewContext();
        var environments = new EnvironmentRepository(writing);
        var instances = new EnvironmentInstanceRepository(writing);

        var (environment, actor) = NewEnvironment();

        var inForce = environment.PublishNewVersion(
            "1.0", ABlueprintVersion, Hosting.On(ATarget), null, false,
            [.. published.Select(name => Slot(name))], null, null, null, actor);

        var draft = environment.DraftNewVersion(
            "2.0", ABlueprintVersion, Hosting.On(ATarget), null, false,
            [.. drafted.Select(name => draftAfterFirst?.Contains(name) == true ? Slot(name).DependingOn([drafted[0]]) : Slot(name))],
            null, null, null, actor);

        environments.Add(environment);

        foreach (var name in realised)
        {
            var desired = EnvironmentDesiredState.For(inForce, inForce.FindSlot(name) ?? new SlotDefinition(name, null));

            var instance = new SlotInstance(environment.ToRef(), name, desired, environment.OwnerId, actor);

            if (draining?.Contains(name) == true)
                instance.Drain(until: null, reason: null, actor);

            instances.Add(instance);
        }

        await writing.SaveChangesAsync();

        return (environment.Id, draft.Id);
    }

    private async Task<EnvironmentImpactModel> AnalyseAsync(Guid environmentId, Guid versionId)
    {
        await using var reading = _database.NewContext();

        return await new AnalyseEnvironmentVersionImpactQueryHandler(
                new EnvironmentRepository(reading),
                new EnvironmentInstanceRepository(reading),
                new WorkloadInstanceRepository(reading),
                new BlueprintRepository(reading),
                new WorkflowRepository(reading),
                new TestOwnershipGuard())
            .Handle(
                new AnalyseEnvironmentVersionImpactQuery(environmentId, versionId),
                CancellationToken.None);
    }
}
