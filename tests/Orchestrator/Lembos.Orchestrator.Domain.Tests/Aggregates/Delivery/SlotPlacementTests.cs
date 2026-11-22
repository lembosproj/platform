using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// Where a slot runs is a decision the version writes down, not the result of a search. These are the
/// rules that make it one: a slot inherits the environment's target, leaving it is refused unless the
/// version permits it, and two slots share a landing zone exactly when they would build the same one.
/// </summary>
[TestClass]
public class SlotPlacementTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();

    private static EntityRef ATarget() => EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    private static EntityRef ABlueprintVersion() => EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());

    private static Environment AnEnvironment() =>
        new(QualifiedName.In("payments", "prod"),
            EnvironmentType.Dedicated, EnvironmentStage.Production, OwnerId, null, null);

    private static SlotDefinition Slot(
        string name,
        EntityRef? target = null,
        params SlotDimension[] dimensions) =>
        new(name, dimensions, null, target is null ? null : [new EnvironmentTarget(target, ExecutionTargetType.AwsAccount)]);

    // ── Inheriting the environment's target ──

    [TestMethod]
    public void ASlotNamingNoTarget_RunsAgainstTheEnvironments()
    {
        // Given
        var environment = AnEnvironment();
        var target = ATarget();

        // When
        var version = environment.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(target), null, false,
            [Slot("de", dimensions: SlotDimension.Of("country", "DE"))],
            null, null, "seeded", null);

        // Then — the common shape, and the reason the target is declared once rather than per slot.
        Assert.AreEqual(target, version.EffectiveTargetFor(version.FindSlot("de")!, TargetKey.Parse("aws"))!.TargetRef);
    }

    [TestMethod]
    public void ASlotNamingAnotherTarget_IsRefusedUnlessTheVersionPermitsIt()
    {
        // Given
        var environment = AnEnvironment();

        // When
        var publish = () => environment.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(ATarget()), null, allowsCrossTargetSlots: false,
            [Slot("sg", ATarget())],
            null, null, "seeded", null);

        // Then
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(publish);
        Assert.Contains("does not permit", error.Message);
    }

    // Why: a regulated split — German data in the EU account, APAC in another — must not have to fork the
    // environment, because promotion and "what is running in production" both depend on slots
    // subdividing one.
    [TestMethod]
    public void ASlotNamingAnotherTarget_IsAllowedWhenTheVersionOptsIn()
    {
        // Given
        var environment = AnEnvironment();
        var apac = ATarget();

        // When
        var version = environment.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(ATarget()), null, allowsCrossTargetSlots: true,
            [Slot("de"), Slot("sg", apac)],
            null, null, "seeded", null);

        // Then
        Assert.AreEqual(apac, version.EffectiveTargetFor(version.FindSlot("sg")!, TargetKey.Parse("aws"))!.TargetRef);
    }

    [TestMethod]
    public void EveryCrossingSlot_IsNamedTogetherRatherThanOneAtATime()
    {
        // Given
        var environment = AnEnvironment();

        // When
        var publish = () => environment.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(ATarget()), null, false,
            [Slot("de"), Slot("sg", ATarget()), Slot("hk", ATarget())],
            null, null, "seeded", null);

        // Then — an author who meant it will have written several.
        var error = Assert.ThrowsExactly<OrchestratorDomainException>(publish);
        Assert.Contains("hk", error.Message);
        Assert.Contains("sg", error.Message);
    }

    // ── What a slot may name ──

    [TestMethod]
    public void ASlotNamingSomethingOtherThanAnExecutionTarget_IsRefused()
    {
        // Given / When
        var build = () => new SlotDefinition(
            "de", null, null,
            [new EnvironmentTarget(ABlueprintVersion(), ExecutionTargetType.AwsAccount)]);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(build);
    }

    // Why: every slot shares one blueprint version — the environment's — and differs by its values.
    [TestMethod]
    public void ASlotMaySupplyValuesForItsBlueprintsSlotLevel()
    {
        var environment = AnEnvironment();

        var version = environment.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(ATarget()), null, false,
            [new SlotDefinition("de", null, null, null, [InputValue.Literal("quota", "10")])],
            null, null, "seeded", null);

        Assert.HasCount(1, version.FindSlot("de")!.InputValues);
        Assert.IsNotNull(version.SlotBuildSignature(version.FindSlot("de")!));
    }

    // ── Which slots share a landing zone ──

    [TestMethod]
    public void SlotsDifferingOnlyInANonPlacementDimension_ShareOneFoundation()
    {
        // Given
        var environment = AnEnvironment();

        // When
        var version = environment.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(ATarget()), null, false,
            [
                Slot("de", dimensions: SlotDimension.Of("region", "eu-west-1")),
                Slot("nl", dimensions: SlotDimension.Of("region", "eu-west-1"))
            ],
            null, null, "seeded", null);

        // Then
        var groups = version.GroupSlotsByFoundation();
        Assert.HasCount(1, groups);
        Assert.AreSequenceEqual(["de", "nl"], [.. groups.Single().SlotNames]);
    }

    // Why: a VPC and a cluster are regional, so two slots in different regions genuinely need two
    // landing zones. Nothing special-cases region — they simply feed the foundation different inputs.
    [TestMethod]
    public void SlotsInDifferentRegions_GetTheirOwnFoundation()
    {
        // Given
        var environment = AnEnvironment();

        // When
        var version = environment.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(ATarget()), null, false,
            [
                Slot("de", dimensions: SlotDimension.Of("region", "eu-west-1")),
                Slot("sg", dimensions: SlotDimension.Of("region", "ap-southeast-1"))
            ],
            null, null, "seeded", null);

        // Then
        Assert.HasCount(2, version.GroupSlotsByFoundation());
    }

    // ── The target is part of what a version is ──

    [TestMethod]
    public void MovingASlotToAnotherAccount_ChangesTheVersionsContentHash()
    {
        // Given
        var environment = AnEnvironment();
        var home = ATarget();

        var first = environment.DraftNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(home), null, true, [Slot("de")], null, null, "seeded", null);
        var before = first.ContentHash;

        // When
        environment.SetDraftSlot(first.Id, "de", Slot("de", ATarget()), null);

        // Then — publishing it means something different, so it cannot hash the same.
        Assert.AreNotEqual(before, first.ContentHash);
    }
}
