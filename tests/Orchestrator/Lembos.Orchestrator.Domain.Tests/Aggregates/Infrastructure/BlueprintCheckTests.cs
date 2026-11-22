using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// A version is published only once a check has found its artifact, and a check is asked for whenever what it
/// would find could have changed.
/// </summary>
[TestClass]
public class BlueprintCheckTests
{
    private static ComponentBlueprint CreateBlueprint() =>
        new(QualifiedName.In("platform", "web-service"), BlueprintToolType.Helm, Guid.CreateVersion7(), null, null);

    private static BlueprintArtifactSource Source(string reference = "v1.0.0") =>
        new GitSource("https://github.com/acme/charts", reference, "web-service");

    private static BlueprintVersion Draft(WorkloadBlueprint blueprint, BlueprintArtifactSource? source = null) =>
        blueprint.DraftNewVersion("1.0.0", source ?? Source(), new HelmTool(version: "3.16.2"), null, null);

    private static void Found(Blueprint blueprint, BlueprintVersion version, string digest = "abc123") =>
        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null, digest, DateTimeOffset.UtcNow);

    // ── Asking ──

    [TestMethod]
    public void DraftNewVersion_AsksForACheck()
    {
        // Given
        var blueprint = CreateBlueprint();

        // When
        var draft = Draft(blueprint);

        // Then
        Assert.IsTrue(draft.IsCheckPending);
        var asked = blueprint.DomainEvents!.OfType<BlueprintVersionCheckRequestedDomainEvent>().Single();
        Assert.AreEqual(draft.Id, asked.VersionId);
    }

    [TestMethod]
    public void RecordVersionAvailability_AnswersTheOutstandingCheck()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint);

        // When
        Found(blueprint, draft);

        // Then
        Assert.IsFalse(draft.IsCheckPending);
        Assert.AreEqual(BlueprintVersionAvailability.Available, draft.AvailabilityStatus);
    }

    // Why: a draft re-pointed at another repository is a different artifact. Keeping the old Available would let
    // it be published on the strength of a fetch of something else.
    [TestMethod]
    public void SavingANewSourceUnchecked_ForgetsTheOldAnswerAndAsksAgain()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint);
        Found(blueprint, draft);
        blueprint.ClearDomainEvents();

        // When
        blueprint.SaveDraftSourceUnchecked(draft.Id, level: null, Source("v2.0.0"), null);

        // Then
        Assert.AreEqual(BlueprintVersionAvailability.Unknown, draft.AvailabilityStatus);
        Assert.IsNull(draft.ResolvedDigest);
        Assert.IsTrue(draft.IsCheckPending);
        Assert.HasCount(1, blueprint.DomainEvents!.OfType<BlueprintVersionCheckRequestedDomainEvent>());
    }

    // Why: editing another section leaves the artifact where it was. Re-checking it would make every edit wait on
    // a fetch for an answer that cannot have changed.
    [TestMethod]
    public void EditingAnotherSection_KeepsTheAnswer()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint);
        Found(blueprint, draft);
        blueprint.ClearDomainEvents();

        // When
        blueprint.UpdateDraftTool(draft.Id, new ToolChoice(BlueprintToolType.Helm, "3.16.2"), null);
        blueprint.AddDraftInput(draft.Id, null, Declare.SuppliedBy(InputProvider.Spec, "replicas"), null);

        // Then
        Assert.AreEqual(BlueprintVersionAvailability.Available, draft.AvailabilityStatus);
        Assert.IsEmpty(blueprint.DomainEvents!.OfType<BlueprintVersionCheckRequestedDomainEvent>());
    }

    [TestMethod]
    public void RequestVersionCheck_AsksAgainForAPublishedVersion()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint);
        Found(blueprint, draft);
        blueprint.PublishVersion(draft.Id, null);
        blueprint.ClearDomainEvents();

        // When
        blueprint.RequestVersionCheck(draft.Id, null);

        // Then
        Assert.IsTrue(draft.IsCheckPending);
        Assert.AreEqual(BlueprintVersionAvailability.Available, draft.AvailabilityStatus);
        Assert.HasCount(1, blueprint.DomainEvents!.OfType<BlueprintVersionCheckRequestedDomainEvent>());
    }

    // Why: the check an ask makes is made as whoever asked. Without the asker kept, a check somebody asked for reads as
    // the platform's.
    [TestMethod]
    public void RequestVersionCheck_KeepsWhoAsked()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint);
        Found(blueprint, draft);
        var asker = Guid.CreateVersion7();

        // When
        blueprint.RequestVersionCheck(draft.Id, asker);

        // Then
        Assert.AreEqual(asker, draft.CheckRequestedById);
    }

    // ── The publish gate ──

    // Why: published is the point after which something may pin a version. An artifact nobody has found would
    // fail its first deployment, after somebody had already been told yes.
    [TestMethod]
    public void PublishVersion_BeforeACheckHasAnswered_IsRefused()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint);

        // When
        var publish = () => blueprint.PublishVersion(draft.Id, null);

        // Then
        Assert.Contains("still being checked", Assert.ThrowsExactly<OrchestratorDomainException>(publish).Message);
        Assert.AreEqual(VersionStatus.Draft, draft.Status);
    }

    [TestMethod]
    public void PublishVersion_WhenTheCheckDidNotFindTheArtifact_IsRefusedWithWhatItFound()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint);
        blueprint.RecordVersionAvailability(
            draft.Id, BlueprintVersionAvailability.Unauthorized, "asked for credentials", null, DateTimeOffset.UtcNow);

        // When
        var publish = () => blueprint.PublishVersion(draft.Id, null);

        // Then
        var refusal = Assert.ThrowsExactly<OrchestratorDomainException>(publish).Message;
        Assert.Contains("Unauthorized", refusal);
        Assert.Contains("asked for credentials", refusal);
        Assert.Contains("credential that opens its repository", refusal);
    }

    // Why: a pinned digest the reference no longer resolves to means the artifact moved under a reference meant
    // to be immutable — the supply-chain signal pinning exists for.
    [TestMethod]
    public void PublishVersion_WhenThePinnedDigestNoLongerMatches_IsRefused()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = blueprint.DraftNewVersion("1.0.0", Source().WithDigest("abc123"), new HelmTool(version: "3.16.2"),
            null, null);
        blueprint.RecordVersionAvailability(
            draft.Id, BlueprintVersionAvailability.DigestMismatch, "moved", "def456", DateTimeOffset.UtcNow);

        // When
        var publish = () => blueprint.PublishVersion(draft.Id, null);

        // Then
        Assert.Contains("def456", Assert.ThrowsExactly<OrchestratorDomainException>(publish).Message);
    }

    [TestMethod]
    public void PublishVersion_OnceTheArtifactIsFound_Publishes()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint);
        Found(blueprint, draft);

        // When
        blueprint.PublishVersion(draft.Id, null);

        // Then
        Assert.AreEqual(VersionStatus.Published, draft.Status);
        Assert.IsTrue(draft.IsRunnable);
    }

    // ── Each level's own answer ──

    private static EnvironmentBlueprint CreateZone() =>
        new(QualifiedName.In("platform", "zone"), BlueprintToolType.Terraform, Guid.CreateVersion7(), null, null);

    /// <summary>A version with a foundation and a slot level, each with its own source.</summary>
    private static EnvironmentBlueprintVersion ZoneDraft(EnvironmentBlueprint zone) =>
        zone.DraftNewVersion(
            "1.0.0", Source(), null, null, null,
            composition: new BlueprintComposition(new TerraformTool(Source("slot-v1")), []));

    private static void FoundLevels(
        Blueprint blueprint, BlueprintVersion version, BlueprintVersionAvailability status, ArtifactFound own, ArtifactFound slot) =>
        blueprint.RecordVersionAvailability(
            version.Id, status, null, "abc123", DateTimeOffset.UtcNow, own: own, slot: slot);

    // Why: the version's one answer is made from both levels. Kept alone, a slot artifact nobody can fetch would show
    // on the foundation too, and its author would look for the fault in the wrong source.
    [TestMethod]
    public void RecordVersionAvailability_KeepsEachLevelsOwnAnswer_BesideTheVersionsOne()
    {
        // Given
        var zone = CreateZone();
        var draft = ZoneDraft(zone);

        // When
        FoundLevels(zone, draft, BlueprintVersionAvailability.Unauthorized,
            new ArtifactFound(BlueprintVersionAvailability.Available, null),
            new ArtifactFound(BlueprintVersionAvailability.Unauthorized, "asked for credentials"));

        // Then
        Assert.AreEqual(BlueprintVersionAvailability.Unauthorized, draft.AvailabilityStatus);
        Assert.AreEqual(BlueprintVersionAvailability.Available, draft.OwnArtifactAvailability);
        Assert.IsNull(draft.OwnArtifactMessage);
        Assert.AreEqual(BlueprintVersionAvailability.Unauthorized, draft.SlotArtifactAvailability);
        Assert.AreEqual("asked for credentials", draft.SlotArtifactMessage);
    }

    // Why: a level's answer is read back as one of the closed set. An undefined value stored there would be shown as a
    // number, or fail every read of the version.
    [TestMethod]
    public void RecordAvailability_WithAnUndefinedLevelStatus_IsRefused_AndRecordsNothing()
    {
        // Given
        var zone = CreateZone();
        var draft = ZoneDraft(zone);
        var undefined = new ArtifactFound((BlueprintVersionAvailability)999, null);
        var found = new ArtifactFound(BlueprintVersionAvailability.Available, null);

        // When
        var ownUndefined = () => zone.RecordVersionAvailability(
            draft.Id, BlueprintVersionAvailability.Available, null, "abc123", DateTimeOffset.UtcNow, own: undefined, slot: found);
        var slotUndefined = () => draft.RecordAvailability(
            BlueprintVersionAvailability.Available, null, "abc123", DateTimeOffset.UtcNow, own: found, slot: undefined);

        // Then
        Assert.Contains("level's artifact", Assert.ThrowsExactly<OrchestratorDomainException>(ownUndefined).Message);
        Assert.Contains("level's artifact", Assert.ThrowsExactly<OrchestratorDomainException>(slotUndefined).Message);
        Assert.AreEqual(BlueprintVersionAvailability.Unknown, draft.AvailabilityStatus);
        Assert.IsNull(draft.OwnArtifactAvailability);
        Assert.IsNull(draft.SlotArtifactAvailability);
    }

    // Why: a level re-pointed at another source is a different artifact. A level's old "Available" kept beside the
    // version's Unknown would tell its author the new source was found.
    [TestMethod]
    public void SavingANewSourceUnchecked_ForgetsEachLevelsAnswer_WithTheRest()
    {
        // Given
        var zone = CreateZone();
        var draft = ZoneDraft(zone);
        FoundLevels(zone, draft, BlueprintVersionAvailability.Available,
            new ArtifactFound(BlueprintVersionAvailability.Available, null),
            new ArtifactFound(BlueprintVersionAvailability.Available, "found"));

        // When
        zone.SaveDraftSourceUnchecked(draft.Id, EnvironmentLevel.Slot, Source("slot-v2"), null);

        // Then
        Assert.AreEqual(BlueprintVersionAvailability.Unknown, draft.AvailabilityStatus);
        Assert.IsNull(draft.OwnArtifactAvailability);
        Assert.IsNull(draft.OwnArtifactMessage);
        Assert.IsNull(draft.SlotArtifactAvailability);
        Assert.IsNull(draft.SlotArtifactMessage);
    }

    // Why: a proposed source found becomes the level's own, and the version is Available on the strength of that fetch.
    // The own level's "Not found" from the check before it, left beside that, would tell the author the new source is
    // missing too.
    [TestMethod]
    public void AProposedSourceFound_OnAVersionWithNoSlotLevel_IsTheOwnLevelsAnswerToo()
    {
        // Given
        var blueprint = CreateBlueprint();
        var draft = Draft(blueprint);
        blueprint.RecordVersionAvailability(
            draft.Id, BlueprintVersionAvailability.NotFound, "no such tag", null, DateTimeOffset.UtcNow,
            own: new ArtifactFound(BlueprintVersionAvailability.NotFound, "no such tag"));
        blueprint.ProposeDraftSource(draft.Id, level: null, Source("v1.0.1"), null);

        // When
        var promoted = blueprint.RecordDraftSourceCheck(
            draft.Id, Source("v1.0.1"), BlueprintVersionAvailability.Available, null, "def456", DateTimeOffset.UtcNow);

        // Then
        Assert.IsTrue(promoted);
        Assert.AreEqual(BlueprintVersionAvailability.Available, draft.AvailabilityStatus);
        Assert.AreEqual(BlueprintVersionAvailability.Available, draft.OwnArtifactAvailability);
        Assert.IsNull(draft.OwnArtifactMessage);
    }

    // Why: with a slot level beside it, a found proposed source says nothing of the other level. Each level's old answer
    // kept would show a level as checked against a source nobody has checked.
    [TestMethod]
    public void AProposedSourceFound_OnAVersionWithASlotLevel_ForgetsEachLevelsAnswer()
    {
        // Given
        var zone = CreateZone();
        var draft = ZoneDraft(zone);
        FoundLevels(zone, draft, BlueprintVersionAvailability.NotFound,
            new ArtifactFound(BlueprintVersionAvailability.NotFound, "no such tag"),
            new ArtifactFound(BlueprintVersionAvailability.Available, null));
        zone.ProposeDraftSource(draft.Id, EnvironmentLevel.Foundation, Source("v1.0.1"), null);

        // When
        var promoted = zone.RecordDraftSourceCheck(
            draft.Id, Source("v1.0.1"), BlueprintVersionAvailability.Available, null, "def456", DateTimeOffset.UtcNow);

        // Then
        Assert.IsTrue(promoted);
        Assert.AreEqual(BlueprintVersionAvailability.Unknown, draft.AvailabilityStatus);
        Assert.IsNull(draft.OwnArtifactAvailability);
        Assert.IsNull(draft.SlotArtifactAvailability);
    }

    // Why: a level's answer is the blueprint's state. Without the touch, a save made from the old answer would not
    // conflict, and the blueprint would not say it changed. The version's one answer stayed the same, so nothing is
    // announced.
    [TestMethod]
    public void RecordVersionAvailability_WhenOnlyALevelsAnswerChanged_TouchesTheBlueprint_WithNoAvailabilityEvent()
    {
        // Given
        var zone = CreateZone();
        var draft = ZoneDraft(zone);
        FoundLevels(zone, draft, BlueprintVersionAvailability.Unauthorized,
            new ArtifactFound(BlueprintVersionAvailability.Available, null),
            new ArtifactFound(BlueprintVersionAvailability.Unauthorized, null));
        zone.ClearDomainEvents();
        var before = zone.ConcurrencyToken;

        // When
        FoundLevels(zone, draft, BlueprintVersionAvailability.Unauthorized,
            new ArtifactFound(BlueprintVersionAvailability.Unauthorized, null),
            new ArtifactFound(BlueprintVersionAvailability.Available, null));

        // Then
        Assert.AreEqual(before + 1, zone.ConcurrencyToken);
        Assert.AreEqual(BlueprintVersionAvailability.Unauthorized, draft.OwnArtifactAvailability);
        Assert.AreEqual(BlueprintVersionAvailability.Available, draft.SlotArtifactAvailability);
        Assert.IsEmpty(zone.DomainEvents?.OfType<BlueprintVersionAvailabilityChangedDomainEvent>() ?? []);
    }

    // Why: a periodic check that finds the same thing again changes nothing. Touching the blueprint then would make
    // every edit made meanwhile conflict for no reason.
    [TestMethod]
    public void RecordVersionAvailability_WithTheSameAnswers_LeavesTheBlueprintUntouched()
    {
        // Given
        var zone = CreateZone();
        var draft = ZoneDraft(zone);
        var own = new ArtifactFound(BlueprintVersionAvailability.Available, null);
        var slot = new ArtifactFound(BlueprintVersionAvailability.Unauthorized, null);
        FoundLevels(zone, draft, BlueprintVersionAvailability.Unauthorized, own, slot);
        var before = zone.ConcurrencyToken;

        // When
        FoundLevels(zone, draft, BlueprintVersionAvailability.Unauthorized, own, slot);

        // Then
        Assert.AreEqual(before, zone.ConcurrencyToken);
    }
}
