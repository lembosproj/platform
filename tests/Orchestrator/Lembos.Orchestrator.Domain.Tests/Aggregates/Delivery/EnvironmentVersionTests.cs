using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// An Environment is identity; an <see cref="EnvironmentVersion"/> is everything decidable about it —
/// the substrate it realises, what may host it, the slots it offers, and the facts it publishes.
/// <para>
/// The slot set living on the version is the point: adding a slot is a decision to occupy more
/// slots and removing one is a decision to stop, and both should be published acts with an author
/// and a drift consequence rather than edits that take effect the next time something happens to
/// deploy.
/// </para>
/// </summary>
[TestClass]
public class EnvironmentVersionTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();

    /// <summary>
    /// The account these environments run against. Named rather than matched: a version says where
    /// it runs, and publishing checks that target rather than searching for one.
    /// </summary>
    private static readonly EntityRef ATarget =
        EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    private static Environment CreateEnvironment(
        EnvironmentStage? stage = null,
        EnvironmentType type = EnvironmentType.Dedicated) =>
        new(
            QualifiedName.In("payments", "prod"),
            type,
            stage ?? EnvironmentStage.Production,
            OwnerId,
            null,
            null);

    private static EnvironmentVersion Publish(
        Environment environment,
        string versionTag = "1.0.0",
        EntityRef? substrate = null,
        IEnumerable<SlotDefinition>? slots = null,
        IEnumerable<EnvironmentOutput>? declaredOutputs = null,
        IEnumerable<InputValue>? inputValues = null) =>
        environment.PublishNewVersion(
            versionTag, substrate ?? ABlueprintVersion(), Hosting.On(ATarget), null, false, slots, declaredOutputs, inputValues,
            null, null);

    private static EntityRef ABlueprintVersion() =>
        EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());

    // ── What each level is built from ──

    // Why: drift means "what was built is not what is asked for", so a change that no run builds — a
    // published output — must not change what the foundation is judged against.
    [TestMethod]
    public void TheFoundationSignature_IgnoresDeclarationsNothingBuilds()
    {
        var environment = CreateEnvironment();
        var first = Publish(environment, "1.0.0", substrate: ABlueprintVersion());
        var foundation = first.BlueprintVersionRef;

        var withAnOutput = environment.PublishNewVersion(
            "1.0.1", foundation, Hosting.On(ATarget), null, false, null,
            [new EnvironmentOutput("ingressDomain", "\"example.com\"")], null, null, null);

        Assert.AreEqual(first.FoundationBuildSignature(), withAnOutput.FoundationBuildSignature());
        Assert.AreNotEqual(first.ContentHash, withAnOutput.ContentHash);
    }

    // Why: the other side of the same line. A different blueprint version is a different build, and has to read
    // as one.
    [TestMethod]
    public void TheFoundationSignature_ChangesWithTheBlueprintVersion()
    {
        var environment = CreateEnvironment();
        var first = Publish(environment, "1.0.0", substrate: ABlueprintVersion());
        var second = Publish(environment, "1.1.0", substrate: ABlueprintVersion());

        Assert.AreNotEqual(first.FoundationBuildSignature(), second.FoundationBuildSignature());
    }

    // Why: a slot level is built from its environment's blueprint, so it has a signature exactly
    // when the environment builds anything — and output overrides are declarations, not inputs to a build.
    [TestMethod]
    public void ASlotSignature_CoversOnlyWhatItsLevelReads()
    {
        var blueprintVersion = ABlueprintVersion();
        var slot = new SlotDefinition("de", [SlotDimension.Of("country", "DE")]);
        var withAnOverride = new SlotDefinition("de", [SlotDimension.Of("country", "DE")],
            [new EnvironmentOutput("psp", "\"adyen\"")]);
        var elsewhere = new SlotDefinition("de", [SlotDimension.Of("country", "AT")]);

        Assert.IsNull(slot.BuildSignature(null));
        Assert.AreEqual(slot.BuildSignature(blueprintVersion), withAnOverride.BuildSignature(blueprintVersion));
        Assert.AreNotEqual(slot.BuildSignature(blueprintVersion), elsewhere.BuildSignature(blueprintVersion));
        Assert.AreNotEqual(slot.BuildSignature(blueprintVersion), slot.BuildSignature(ABlueprintVersion()));
    }

    // Why: the foundation builds the landing zone every slot shares and nothing on top of it, so what it stands as
    // answers its own instance and never claims a slot level while the environment builds one.
    [TestMethod]
    public void ABuiltFoundation_StandsAsItsVersionAsks_AndClaimsNoSlot()
    {
        var version = Publish(CreateEnvironment(), substrate: ABlueprintVersion(), slots: [new SlotDefinition("de", null)]);
        var slot = version.FindSlot("de")!;

        var built = EnvironmentObservedState.FoundationBuilt(version, EnvironmentDesiredState.ForFoundation(version));

        Assert.AreEqual(version.FoundationBuildSignature(), built.Signature);
        Assert.IsTrue(built.Matches(EnvironmentDesiredState.ForFoundation(version)));
        Assert.IsFalse(built.Matches(EnvironmentDesiredState.For(version, slot)));
    }

    // Why: once its slot level is built, the slot is exactly what its version asks for.
    [TestMethod]
    public void BuildingASlot_LeavesItMatchingItsVersion()
    {
        var version = Publish(CreateEnvironment(), substrate: ABlueprintVersion(), slots: [new SlotDefinition("de", null)]);
        var slot = version.FindSlot("de")!;
        var desired = EnvironmentDesiredState.For(version, slot);

        var built = EnvironmentObservedState.SlotBuilt(version, slot, desired);

        Assert.IsTrue(built.Matches(desired));
    }

    // ── Slots are versioned intent ──

    // Why: every environment offers at least one slot, so an instance is keyed uniformly and no
    // caller has to handle "environment with no slots" as a special case. A version that names
    // none means "not subdivided" rather than "unusable".
    [TestMethod]
    public void AVersionDeclaringNoSlots_GetsTheImplicitDefaultSlot()
    {
        // Given / When
        var version = Publish(CreateEnvironment());

        // Then
        Assert.HasCount(1, version.Slots);
        Assert.AreEqual(SlotDefinition.DefaultSlotName, version.Slots[0].Name);
        Assert.IsTrue(version.Slots[0].IsDefault);
    }

    // Why: an environment subdivided into de and se should not also carry an unnamed slot nothing
    // places into, which would show up as a phantom instance in every report.
    [TestMethod]
    public void AVersionDeclaringNamedSlotsAndTheDefault_IsRefused()
    {
        // Given / When
        var publish = () => Publish(CreateEnvironment(), slots:
        [
            new SlotDefinition("de", [SlotDimension.Of("country", "DE")]),
            SlotDefinition.Default()
        ]);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(publish);
        Assert.Contains("not subdivided", error.Message);
    }

    [TestMethod]
    public void AVersionDeclaringTwoSlotsOfOneName_IsRefused()
    {
        // Given / When
        var publish = () => Publish(CreateEnvironment(), slots:
        [
            new SlotDefinition("de", [SlotDimension.Of("country", "DE")]),
            new SlotDefinition("de", [SlotDimension.Of("country", "AT")])
        ]);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(publish);
        Assert.Contains("already declares a slot", error.Message);
    }

    // Why: a slot claiming country=DE and country=FR is not one slot, it is two, and every
    // downstream matcher would have to guess which was meant.
    [TestMethod]
    public void ASlotWithTwoValuesForOneDimension_IsRefused()
    {
        // Given / When
        var create = () => new SlotDefinition("eu",
            [SlotDimension.Of("country", "DE"), SlotDimension.Of("country", "FR")]);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(create);
        Assert.Contains("already has a dimension", error.Message);
    }

    // Why: a placement rule selects slots by the dimensions they carry, so matching has to be on
    // "carries all of these" rather than on set equality — a slot with extra axes still qualifies.
    [TestMethod]
    public void SlotsMatching_ReturnsSlotsCarryingEveryRequiredDimension()
    {
        // Given
        var version = Publish(CreateEnvironment(), slots:
        [
            new SlotDefinition("de", [SlotDimension.Of("country", "DE"), SlotDimension.Of("region", "eu")]),
            new SlotDefinition("se", [SlotDimension.Of("country", "SE"), SlotDimension.Of("region", "eu")]),
            new SlotDefinition("sg", [SlotDimension.Of("country", "SG"), SlotDimension.Of("region", "apac")])
        ]);

        // When
        var eu = version.SlotsMatching([SlotDimension.Of("region", "eu")]);

        // Then
        Assert.AreSequenceEqual(["de", "se"], [.. eu.Select(slot => slot.Name)]);
    }

    // Why: the name is the identity across versions — it is what lets an SlotInstance keyed
    // on it survive a republish — so it has to be found the same way however it was typed.
    [TestMethod]
    public void FindSlot_IsCaseInsensitiveBecauseTheNameIsNormalised()
    {
        // Given
        var version = Publish(CreateEnvironment(), slots:
            [new SlotDefinition("DE", [SlotDimension.Of("country", "DE")])]);

        // Then
        Assert.AreEqual("de", version.Slots[0].Name);
        Assert.IsNotNull(version.FindSlot("DE"));
        Assert.IsNotNull(version.FindSlot("de"));
        Assert.IsNull(version.FindSlot("se"));
    }

    // ── Substrate and its values ──

    [TestMethod]
    public void InputValuesWithABlueprintVersion_AreAccepted()
    {
        // Given / When
        var version = Publish(CreateEnvironment(),
            substrate: ABlueprintVersion(),
            inputValues: [InputValue.Literal("nodeCount", "3")]);

        // Then
        Assert.HasCount(1, version.InputValues);
    }

    [TestMethod]
    public void TwoValuesForOneParameter_AreRefused()
    {
        // Given / When
        var publish = () => Publish(CreateEnvironment(),
            substrate: ABlueprintVersion(),
            inputValues:
            [
                InputValue.Literal("nodeCount", "3"),
                InputValue.Literal("nodeCount", "5")
            ]);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(publish);
        Assert.Contains("Duplicate input value", error.Message);
    }

    // Why: without a requirement the binding would be decided by whatever the repository returned
    // first, which is not a decision anyone made.
    [TestMethod]
    public void AVersionNamingNoTarget_IsRefused()
    {
        // Given / When
        var construct = () => new EnvironmentVersion(
            Guid.CreateVersion7(), "1.0.0", ABlueprintVersion(), [], null, false, null, null, null, null, null);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(construct);
        Assert.Contains("at least one execution target", error.Message);
    }

    // Why: a substrate is a blueprint version, not a blueprint or a resource — a reference to
    // anything else would resolve to nothing at realisation time.
    [TestMethod]
    public void ASubstrateThatIsNotABlueprintVersion_IsRefused()
    {
        // Given / When
        var publish = () => Publish(CreateEnvironment(),
            substrate: EntityRef.To(InfrastructureEntityTypes.Blueprint, Guid.CreateVersion7()));

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(publish);
        Assert.Contains("built from a blueprint version", error.Message);
    }

    // ── TTL ──

    // ── Publishing ──

    // Why: republishing has to announce which slots the new declaration offers, because a declared
    // slot with no instance needs realising and a realised slot no longer declared needs draining.
    [TestMethod]
    public void PublishingAVersion_AnnouncesTheSlotsItDeclares()
    {
        // Given
        var environment = CreateEnvironment();

        // When
        Publish(environment, slots:
        [
            new SlotDefinition("de", [SlotDimension.Of("country", "DE")]),
            new SlotDefinition("se", [SlotDimension.Of("country", "SE")])
        ]);

        // Then
        var raised = environment.DomainEvents!
            .OfType<EnvironmentVersionPublishedDomainEvent>().Single();
        Assert.AreSequenceEqual(["de", "se"], [.. raised.SlotNames], SequenceOrder.InAnyOrder);
    }

    // Why: the effective version is what a new realisation pins, and a draft is explicitly not that
    // — staging a version so it can be checked must not change where anything lands.
    [TestMethod]
    public void ADraftedVersion_IsNotTheEffectiveVersion()
    {
        // Given
        var environment = CreateEnvironment();

        // When
        environment.DraftNewVersion("1.0.0", ABlueprintVersion(), Hosting.On(ATarget), null, false, null, null, null, null, null);

        // Then
        Assert.IsNull(environment.EffectiveVersion);
        Assert.IsEmpty(environment.Slots);
    }

    [TestMethod]
    public void TheEffectiveVersion_IsTheLatestPublishedOne()
    {
        // Given
        var environment = CreateEnvironment();
        Publish(environment, "1.0.0", slots: [new SlotDefinition("de", [SlotDimension.Of("country", "DE")])]);

        // When
        var second = Publish(environment, "2.0.0",
            slots:
            [
                new SlotDefinition("de", [SlotDimension.Of("country", "DE")]),
                new SlotDefinition("se", [SlotDimension.Of("country", "SE")])
            ]);

        // Then
        Assert.AreEqual(second.Id, environment.EffectiveVersion!.Id);
        Assert.AreSequenceEqual(["de", "se"], [.. environment.Slots.Select(s => s.Name)]);
    }

    // ── Slots and destinations ──

    private static SlotDefinition Slot(string name, string[]? dependsOn = null) =>
        new(name, [SlotDimension.Of("region", name)], dependsOn: dependsOn);

    // Why: the order a slot is rolled out in is a decision about the environment, not what the slot is built from.
    // Reordering one must not make its realisation look out of date and re-run a production plan to change nothing.
    [TestMethod]
    public void ASlotsOrder_IsPartOfTheContentSignature_NotTheBuildSignature()
    {
        var slot = new SlotDefinition("de", null);
        var blueprintVersion = ABlueprintVersion();

        Assert.AreEqual(slot.BuildSignature(blueprintVersion), slot.DependingOn(["se"]).BuildSignature(blueprintVersion));
        Assert.AreNotEqual(slot.ContentSignature(), slot.DependingOn(["se"]).ContentSignature());
    }

    // Why: an undivided environment's only slot is the default. Subdividing it is the named slots arriving beside the
    // default, whose instance publishing drains, and a later version dropping it once it is empty — the one place the
    // default may sit beside named slots.
    [TestMethod]
    public void AnEnvironment_IsSubdividedBesideTheDefault()
    {
        var environment = CreateEnvironment();
        Publish(environment, "1.0.0");

        Publish(environment, "2.0.0", slots: [SlotDefinition.Default(), Slot("eu"), Slot("us")]);
        var subdivided = Publish(environment, "3.0.0", slots: [Slot("eu"), Slot("us")]);

        Assert.AreSequenceEqual(["eu", "us"], [.. subdivided.Slots.Select(s => s.Name)]);
    }

    // Why: a subdivided environment carrying an unnamed slot nothing places into would show a phantom instance in every
    // report. Only an environment that had the default may keep it beside named slots, while it is subdivided.
    [TestMethod]
    public void TheDefault_BesideNamedSlots_IsRefused_WhereTheVersionInForceHasNoDefault()
    {
        var environment = CreateEnvironment();

        var error = Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            Publish(environment, "1.0.0", slots: [SlotDefinition.Default(), Slot("eu")]));

        Assert.Contains("'default'", error.Message);
    }

    // Why: a slot rolled out after itself is never rolled out; a release along it would wait for it forever.
    [TestMethod]
    public void ASlotDependingOnItself_IsRefused()
    {
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new SlotDefinition("de", null, dependsOn: ["DE"]));
    }

    // Why: a published order names only slots the version declares, and has a first slot; one depending on a slot that is
    // not there, or coming back round, would hold a release at a destination it can never enter.
    [TestMethod]
    public void AVersionWhoseOrderNamesAnUndeclaredSlotOrGoesRound_IsRefused()
    {
        var environment = CreateEnvironment();

        var dangling = Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            Publish(environment, "1.0.0", slots: [Slot("de", dependsOn: ["at"]), Slot("se")]));
        var round = Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            Publish(environment, "1.0.0", slots: [Slot("de", dependsOn: ["se"]), Slot("se", dependsOn: ["de"])]));

        Assert.Contains("'at'", dangling.Message);
        Assert.Contains("depends on itself", round.Message);
    }

    // Why: two versions declaring the same thing are the same declaration. The content hash is what
    // decides whether republishing changed anything, so it must not depend on the version tag.
    [TestMethod]
    public void TwoVersionsDeclaringTheSameThing_ShareAContentHash()
    {
        // Given
        var environment = CreateEnvironment();
        var blueprintVersion = ABlueprintVersion();

        // When
        var first = Publish(environment, "1.0.0", substrate: blueprintVersion,
            slots: [new SlotDefinition("de", [SlotDimension.Of("country", "DE")])]);
        var second = Publish(environment, "2.0.0", substrate: blueprintVersion,
            slots: [new SlotDefinition("de", [SlotDimension.Of("country", "DE")])]);

        // Then
        Assert.AreEqual(first.ContentHash, second.ContentHash);
    }

    [TestMethod]
    public void AddingASlot_ChangesTheContentHash()
    {
        // Given
        var environment = CreateEnvironment();
        var first = Publish(environment, "1.0.0",
            slots: [new SlotDefinition("de", [SlotDimension.Of("country", "DE")])]);

        // When
        var second = Publish(environment, "2.0.0", slots:
        [
            new SlotDefinition("de", [SlotDimension.Of("country", "DE")]),
            new SlotDefinition("se", [SlotDimension.Of("country", "SE")])
        ]);

        // Then
        Assert.AreNotEqual(first.ContentHash, second.ContentHash);
    }

    // ── Archival ──

    // Why: an environment nobody may publish into is not an environment that has vanished. Tearing
    // down its instances as a side effect would be the most destructive silent act in the model.
    [TestMethod]
    public void AnArchivedEnvironment_AcceptsNoNewVersionsAndHasNoEffectiveOne()
    {
        // Given
        var environment = CreateEnvironment();
        Publish(environment);

        // When
        environment.Archive("superseded by prod-eu", null);

        // Then
        Assert.IsNull(environment.EffectiveVersion);
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(() => Publish(environment, "2.0.0"));
        Assert.Contains("accepts no new versions", error.Message);
    }

    [TestMethod]
    public void RestoringAnArchivedEnvironment_BringsBackItsEffectiveVersion()
    {
        // Given
        var environment = CreateEnvironment();
        var version = Publish(environment);
        environment.Archive("mistake", null);

        // When
        environment.Restore(null);

        // Then
        Assert.AreEqual(version.Id, environment.EffectiveVersion!.Id);
    }

    // ── EnvironmentStage ──

    // Why: EnvironmentStage was a free-form string that policies matched "prod" against, so a stage
    // written "production" silently failed to match its own guardrail. Aliases resolve both
    // spellings to one stage.
    [TestMethod]
    [DataRow("prod")]
    [DataRow("production")]
    [DataRow("PRODUCTION")]
    [DataRow("live")]
    public void Stage_ResolvesCommonProductionSpellingsToOneValue(string spelling)
    {
        // Given / When
        var stage = EnvironmentStage.Parse(spelling);

        // Then
        Assert.AreSame(EnvironmentStage.Production, stage);
        Assert.IsTrue(stage.IsProduction);
    }

    // Why: Order is what makes promotion provenance meaningful — "was this tested somewhere less
    // important first" is a comparison, not a naming convention.
    [TestMethod]
    public void Stage_OrdersFromDevelopmentTowardProduction()
    {
        // Given / When / Then
        Assert.IsLessThan(EnvironmentStage.Test.Order, EnvironmentStage.Development.Order);
        Assert.IsLessThan(EnvironmentStage.Staging.Order, EnvironmentStage.Test.Order);
        Assert.IsLessThan(EnvironmentStage.Production.Order, EnvironmentStage.Staging.Order);
    }
}
