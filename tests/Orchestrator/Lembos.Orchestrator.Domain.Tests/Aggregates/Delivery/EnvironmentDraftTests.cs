using Lembos.Core.Delivery;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// An environment version drafted and edited section by section, as a blueprint version is (ADR017).
/// </summary>
[TestClass]
public class EnvironmentDraftTests
{
    private static readonly EntityRef ATarget = Target();

    private static EntityRef Target() => EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    private static EntityRef ABlueprintVersion() =>
        EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());

    private static Environment CreateEnvironment(EnvironmentStage? stage = null) =>
        new(QualifiedName.In("payments", "dev"), EnvironmentType.Dedicated, stage ?? EnvironmentStage.Development,
            Guid.CreateVersion7(), null, null);

    private static SlotDefinition Slot(string name, EntityRef? target = null) =>
        new(name, [SlotDimension.Of("region", name)], targets: target is null ? null : [new EnvironmentTarget(target, ExecutionTargetType.AwsAccount)]);

    private static (Environment Environment, EnvironmentVersion Draft) Draft()
    {
        var environment = CreateEnvironment();
        return (environment, environment.StartDraftVersion("1.0.0", ABlueprintVersion(), Hosting.Entry(ATarget), null, null, null));
    }

    // Why: what a draft is built from is chosen as it starts, so no version is ever without one. Started from another
    // version, the one chosen wins: copying the seed's over it would build the environment from a version nobody picked.
    [TestMethod]
    public void ADraft_IsBuiltFromTheVersionChosenAsItStarts()
    {
        // Given
        var environment = CreateEnvironment();
        var published = environment.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(ATarget), null, false, null, null, null, null, null);
        var chosen = ABlueprintVersion();

        // When
        var fresh = environment.StartDraftVersion("2.0.0", chosen, Hosting.Entry(ATarget), null, null, null);
        var copied = environment.StartDraftVersion("3.0.0", chosen, Hosting.Entry(ATarget), published.Id, null, null);
        Action notABlueprint = () => environment.StartDraftVersion("4.0.0", ATarget, Hosting.Entry(ATarget), null, null, null);

        // Then
        Assert.AreEqual(chosen, fresh.BlueprintVersionRef);
        Assert.AreEqual(chosen, copied.BlueprintVersionRef);
        Assert.Contains("built from a blueprint version", Assert.ThrowsExactly<OrchestratorDomainException>(notABlueprint).Message);
    }

    // Why: starting from the version in force is what authoring a version usually is; the tag is never carried
    // (a duplicate is refused), the target chosen on the sheet wins, and values become rows of the new version.
    [TestMethod]
    public void StartingFromAVersion_CopiesItsContent_OnTheTargetChosen()
    {
        // Given
        var environment = CreateEnvironment();
        var published = environment.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(ATarget), ["pci-dss"], false, [Slot("eu-west")],
            [new EnvironmentOutput("tier", "\"small\"")], [InputValue.Literal("cidr", "\"10.0.0.0/16\"")], null, null);
        var elsewhere = Target();

        // When
        var draft = environment.StartDraftVersion(
            "1.1.0", published.BlueprintVersionRef, Hosting.Entry(elsewhere), published.Id, "Wider subnets.", null);

        // Then
        Assert.AreEqual("1.1.0", draft.VersionTag);
        Assert.AreEqual(elsewhere, draft.Targets.Single().TargetRef);
        Assert.AreEqual(published.BlueprintVersionRef, draft.BlueprintVersionRef);
        Assert.AreSequenceEqual(["eu-west"], draft.Slots.Select(slot => slot.Name).ToList());
        Assert.AreEqual("tier", draft.DeclaredOutputs.Single().Name);
        Assert.AreNotSame(published.InputValues.Single(), draft.InputValues.Single());
        Assert.AreEqual(draft.Id, draft.InputValues.Single().OwnerVersionId);
    }

    // Why: saving a section unchanged — the same notes again — recorded an amendment nobody made, in the audit
    // trail and as an event; a draft edit records one only when something a reader can tell apart changed.
    [TestMethod]
    public void AnEditThatChangesNothing_RecordsNoAmendment()
    {
        // Given
        var (environment, draft) = Draft();
        environment.UpdateDraftNotes(draft.Id, "Noted.", null);
        environment.ClearDomainEvents();

        // When
        environment.UpdateDraftNotes(draft.Id, "Noted.", null);

        // Then
        Assert.IsEmpty((environment.DomainEvents ?? []).OfType<EnvironmentVersionAmendedDomainEvent>());
    }

    // Why: the default slot exists only for an environment that is not subdivided; refusing the first named slot
    // until the author removed a slot they never added would make them undo something they did not do.
    [TestMethod]
    public void TheFirstNamedSlot_TakesTheImplicitDefaultsPlace_AndRemovingTheLastBringsItBack()
    {
        // Given
        var (environment, draft) = Draft();

        // When
        environment.SetDraftSlot(draft.Id, null, Slot("eu-west"), null);
        var named = draft.Slots.Select(slot => slot.Name).ToList();
        environment.RemoveDraftSlot(draft.Id, "eu-west", null);

        // Then
        Assert.AreSequenceEqual(["eu-west"], named);
        Assert.IsTrue(draft.Slots.Single().IsDefault);
    }

    // Why: a section refused halfway would leave a draft no caller asked for, and the aggregate has no transaction
    // to roll back.
    [TestMethod]
    public void ARefusedSection_LeavesTheDraftAsItWas()
    {
        // Given
        var (environment, draft) = Draft();
        environment.SetDraftSlot(draft.Id, null, Slot("eu-west"), null);
        var hash = draft.ContentHash;

        // When
        var crossing = () => environment.SetDraftSlot(draft.Id, null, Slot("us-east", Target()), null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(crossing);
        Assert.AreSequenceEqual(["eu-west"], draft.Slots.Select(slot => slot.Name).ToList());
        Assert.AreEqual(hash, draft.ContentHash);
    }

    // Why: a slot replaced under a new name is a rename, and a name another slot holds is two slots competing for
    // one key.
    [TestMethod]
    public void ASlotReplaced_IsRenamedInPlace_AndRefusesANameTaken()
    {
        // Given
        var (environment, draft) = Draft();
        environment.SetDraftSlot(draft.Id, null, Slot("eu-west"), null);
        environment.SetDraftSlot(draft.Id, null, Slot("us-east"), null);

        // When
        environment.SetDraftSlot(draft.Id, "eu-west", Slot("eu-central"), null);

        // Then
        Assert.AreSequenceEqual(["eu-central", "us-east"], draft.Slots.Select(slot => slot.Name).ToList());
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            environment.SetDraftSlot(draft.Id, "eu-central", Slot("us-east"), null));
    }

    // Why: an output and a value are each one per name; a second set is a correction, not a second answer.
    [TestMethod]
    public void AnOutputOrAValueSetAgain_ReplacesTheFirst()
    {
        // Given
        var (environment, draft) = Draft();
        environment.SetDraftBlueprintVersion(draft.Id, ABlueprintVersion(), null);

        // When
        environment.SetDraftOutput(draft.Id, new EnvironmentOutput("tier", "\"small\""), null);
        environment.SetDraftOutput(draft.Id, new EnvironmentOutput("tier", "\"large\""), null);
        environment.SetDraftInputValue(draft.Id, InputValue.Literal("cidr", "\"10.0.0.0/16\""), null);
        environment.SetDraftInputValue(draft.Id, InputValue.Literal("cidr", "\"10.1.0.0/16\""), null);

        // Then
        Assert.AreEqual("\"large\"", draft.DeclaredOutputs.Single().Json);
        Assert.AreEqual(new LiteralExpression("\"10.1.0.0/16\""), draft.InputValues.Single().Expression);
    }

    // Why: the order is set whole — what every slot depends on at once — so a slot the order leaves out depends on none,
    // rather than keeping an order nobody chose this time.
    [TestMethod]
    public void TheSlotOrder_IsSetWhole_AndASlotLeftOutDependsOnNone()
    {
        // Given
        var (environment, draft) = Draft();
        environment.SetDraftSlot(draft.Id, null, Slot("eu-west"), null);
        environment.SetDraftSlot(draft.Id, null, Slot("eu-north"), null);
        environment.SetDraftSlot(draft.Id, null, Slot("us-east"), null);
        environment.SetDraftSlotOrder(draft.Id, Order(("eu-north", ["eu-west"]), ("us-east", ["eu-west"])), null);

        // When
        environment.SetDraftSlotOrder(draft.Id, Order(("us-east", ["eu-north"])), null);

        // Then
        Assert.IsEmpty(draft.Slots.Single(slot => slot.Name == "eu-north").DependsOn);
        Assert.AreSequenceEqual(["eu-north"], [.. draft.Slots.Single(slot => slot.Name == "us-east").DependsOn]);
    }

    // Why: an order naming a slot the draft does not declare, or one that comes back round to where it started, has no
    // first slot to roll out — a release along it would wait forever.
    [TestMethod]
    public void ASlotOrder_NamingAnUndeclaredSlotOrGoingRound_IsRefused()
    {
        // Given
        var (environment, draft) = Draft();
        environment.SetDraftSlot(draft.Id, null, Slot("eu-west"), null);
        environment.SetDraftSlot(draft.Id, null, Slot("eu-north"), null);

        // When / Then
        var stray = Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            environment.SetDraftSlotOrder(draft.Id, Order(("eu-north", ["us-east"])), null));
        var round = Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            environment.SetDraftSlotOrder(draft.Id, Order(("eu-north", ["eu-west"]), ("eu-west", ["eu-north"])), null));

        Assert.Contains("'us-east'", stray.Message);
        Assert.Contains("depends on itself", round.Message);
    }

    // Why: the order is part of the slots it names — renaming a slot must not leave the slots after it depending on a name
    // gone, and removing one must not leave them waiting for a slot that will never be rolled out.
    [TestMethod]
    public void RenamingOrRemovingASlot_CarriesTheOrderOfTheSlotsAfterIt()
    {
        // Given
        var (environment, draft) = Draft();
        environment.SetDraftSlot(draft.Id, null, Slot("eu-west"), null);
        environment.SetDraftSlot(draft.Id, null, Slot("eu-north"), null);
        environment.SetDraftSlot(draft.Id, null, Slot("us-east"), null);
        environment.SetDraftSlotOrder(draft.Id, Order(("eu-north", ["eu-west"]), ("us-east", ["eu-west", "eu-north"])), null);

        // When
        environment.SetDraftSlot(draft.Id, "eu-west", Slot("eu-central"), null);
        environment.RemoveDraftSlot(draft.Id, "eu-north", null);

        // Then
        Assert.AreSequenceEqual(["eu-central"], [.. draft.Slots.Single(slot => slot.Name == "us-east").DependsOn]);
    }

    private static Dictionary<string, IReadOnlyList<string>> Order(params (string Slot, string[] DependsOn)[] order) =>
        order.ToDictionary(entry => entry.Slot, entry => (IReadOnlyList<string>)entry.DependsOn);

    // Why: an input answered a part at a time is saved as one change — a member dropped in the sheet must not linger as
    // a stale value beside the ones written, and a value for another input is not this change's to make.
    [TestMethod]
    public void AnInputSetWhole_ReplacesEveryPartOfIt_AndRefusesAnotherInputsValue()
    {
        // Given
        var (environment, draft) = Draft();
        environment.SetDraftBlueprintVersion(draft.Id, ABlueprintVersion(), null);
        environment.SetDraftInputValue(draft.Id, InputValue.Literal("network.cidr", "\"10.0.0.0/16\""), null);
        environment.SetDraftInputValue(draft.Id, InputValue.Literal("network.zones", "3"), null);
        environment.SetDraftInputValue(draft.Id, InputValue.Literal("region", "\"eu-west-1\""), null);

        // When
        environment.SetDraftInput(draft.Id, "network", [InputValue.Literal("network.cidr", "\"10.1.0.0/16\"")], null);

        // Then
        Assert.AreSequenceEqual(["region", "network.cidr"], draft.InputValues.Select(value => value.Name).ToList());
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            environment.SetDraftInput(draft.Id, "network", [InputValue.Literal("region", "\"x\"")], null));
    }

    // Why: a realisation records the version that built it, so a published version's content must keep
    // describing what was built.
    [TestMethod]
    public void ASection_RefusesAPublishedVersion()
    {
        var (environment, draft) = Draft();
        environment.PublishVersion(draft.Id, null);

        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            environment.SetDraftOutput(draft.Id, new EnvironmentOutput("tier", "\"small\""), null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            environment.UpdateDraftNotes(draft.Id, "Late.", null));
    }

    // Why: each section is routed through the root so the amendment is raised — what audit and the impact
    // analysis's cache listen to — exactly as a whole amendment was.
    [TestMethod]
    public void EverySection_RaisesTheAmendment()
    {
        var (environment, draft) = Draft();
        environment.ClearDomainEvents();

        environment.SetDraftHosting(draft.Id, ["gpu"], allowsCrossTargetSlots: true, null);

        Assert.AreEqual(draft.Id, (environment.DomainEvents ?? []).OfType<EnvironmentVersionAmendedDomainEvent>().Single().VersionId);
    }
}
