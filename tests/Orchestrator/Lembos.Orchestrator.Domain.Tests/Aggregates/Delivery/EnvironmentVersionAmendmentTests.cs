using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Environment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Delivery;

/// <summary>
/// A draft is where an environment is shaped before anything realises it, so it has to be revisable — section by
/// section, as a blueprint version is (ADR017). Without that the only way to change one was to add another version
/// under a different tag, leaving the abandoned tag in the history looking like an environment that once stood.
/// <para>
/// What must survive a section edit is everything publication depends on: a published version is what an
/// <c>SlotInstance</c> records as the thing that realised it, so it must stay frozen, and the rules a new
/// version passes must apply to a revised one identically.
/// </para>
/// </summary>
[TestClass]
public class EnvironmentVersionAmendmentTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();

    /// <summary>
    /// The account these environments run against. Named rather than matched: a version says where
    /// it runs, and publishing checks that target rather than searching for one.
    /// </summary>
    private static readonly EntityRef ATarget =
        EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());

    private static Environment CreateEnvironment(EnvironmentStage? stage = null) =>
        new(
            QualifiedName.In("payments", "staging"),
            EnvironmentType.Dedicated,
            stage ?? EnvironmentStage.Staging,
            OwnerId,
            null,
            null);

    private static EntityRef ABlueprintVersion() =>
        EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7());

    private static EnvironmentVersion Draft(
        Environment environment,
        string versionTag = "1.0.0",
        EntityRef? substrate = null,
        IEnumerable<SlotDefinition>? slots = null,
        IEnumerable<EnvironmentOutput>? declaredOutputs = null,
        IEnumerable<InputValue>? inputValues = null) =>
        environment.DraftNewVersion(
            versionTag, substrate ?? ABlueprintVersion(), Hosting.On(ATarget), null, false, slots, declaredOutputs, inputValues,
            null, null);

    // ── What amending a draft is for ──

    // Why: the whole point. Reshaping a draft leaves one row under one tag, rather than a trail of
    // abandoned tags that read like environments that once stood.
    [TestMethod]
    public void AmendingADraft_ChangesItInPlace()
    {
        // Given
        var environment = CreateEnvironment();
        var draft = Draft(environment, declaredOutputs: [new EnvironmentOutput("baseDomain", "\"old.example.com\"")]);

        // When
        environment.SetDraftSlot(draft.Id, null, new SlotDefinition("de", [SlotDimension.Of("country", "DE")]), null);
        environment.SetDraftOutput(draft.Id, new EnvironmentOutput("baseDomain", "\"new.example.com\""), null);
        environment.UpdateDraftNotes(draft.Id, "narrowed", null);

        // Then
        Assert.HasCount(1, environment.Versions);
        Assert.AreEqual("1.0.0", draft.VersionTag);
        Assert.AreEqual("\"new.example.com\"", draft.FindOutput("baseDomain")!.Json);
        Assert.AreEqual("de", draft.Slots.Single().Name);
        Assert.AreEqual("narrowed", draft.Description);
    }

    // Why: two versions carrying the same bytes should be recognisable as such, which is what makes
    // "did anything actually change" answerable without a field-by-field diff. A section edit that left
    // the hash stale would break that quietly.
    [TestMethod]
    public void AmendingADraft_RecomputesItsContentHash()
    {
        // Given
        var environment = CreateEnvironment();
        var draft = Draft(environment);
        var before = draft.ContentHash;

        // When
        environment.SetDraftSlot(draft.Id, null, new SlotDefinition("se", [SlotDimension.Of("country", "SE")]), null);

        // Then
        Assert.AreNotEqual(before, draft.ContentHash);
    }

    // ── What amending must not let through ──

    // Why: an SlotInstance records the version that realised it, so "why is this cluster
    // shaped like that" must keep its answer. Correcting a published version means publishing
    // another one.
    [TestMethod]
    public void APublishedVersion_CannotBeAmended()
    {
        // Given
        var environment = CreateEnvironment();
        var published = environment.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(ATarget), null, false, null, null, null, null, null);

        // When
        var amend = () => environment.SetDraftHosting(published.Id, null, false, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(amend);
    }

    // Why: the rules a new version passes must apply to a revised one identically, or amending a draft becomes a way
    // around them. A draft is where an author arranges its slots, so the default beside named slots is said in its
    // readiness — and refused at publish — unless the version in force has the default, which is subdividing.
    [TestMethod]
    public void AmendingADraft_ToNamedSlotsBesideADefault_TheVersionInForceLacks_WithholdsIt()
    {
        // Given
        var environment = CreateEnvironment();
        var draft = Draft(environment,
            slots: [new SlotDefinition(SlotDefinition.DefaultSlotName, null, [new EnvironmentOutput("zone", "\"a\"")])]);

        // When
        environment.SetDraftSlot(draft.Id, null, new SlotDefinition("de", [SlotDimension.Of("country", "DE")]), null);

        // Then
        Assert.IsTrue(environment.ReadinessOf(draft).Withholds);
    }

    // Why: an archived environment is not an environment anybody may deploy into, so reshaping a
    // draft for it is work on a promise nobody intends to keep. Restoring it first is the honest
    // order, and it is the same guard new versions pass.
    [TestMethod]
    public void ADraftOnAnArchivedEnvironment_CannotBeAmended()
    {
        // Given
        var environment = CreateEnvironment();
        var draft = Draft(environment);
        environment.Archive("decommissioned", null);

        // When
        var amend = () => environment.UpdateDraftNotes(draft.Id, "late", null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(amend);
    }

    // ── Discarding ──

    // Why: the draft view's Discard. The tag comes back, which is the reason discard is removal
    // rather than withdrawal.
    [TestMethod]
    public void DiscardingADraft_RemovesItAndFreesTheTag()
    {
        // Given
        var environment = CreateEnvironment();
        var draft = Draft(environment, "1.4.0");

        // When
        environment.DiscardDraftVersion(draft.Id, null);
        var reused = Draft(environment, "1.4.0");

        // Then
        Assert.HasCount(1, environment.Versions);
        Assert.AreEqual("1.4.0", reused.VersionTag);
        Assert.AreNotEqual(draft.Id, reused.Id);
    }

    // Why: something may already resolve through a published version, so removing one would break a
    // pin silently — which is what withdrawal exists to avoid.
    [TestMethod]
    public void APublishedVersion_CannotBeDiscarded()
    {
        // Given
        var environment = CreateEnvironment();
        var published = environment.PublishNewVersion(
            "1.0.0", ABlueprintVersion(), Hosting.On(ATarget), null, false, null, null, null, null, null);

        // When
        var discard = () => environment.DiscardDraftVersion(published.Id, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(discard);
        Assert.HasCount(1, environment.Versions);
    }
}
