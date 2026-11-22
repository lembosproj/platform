using Lembos.Core.Infrastructure;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// Blueprint carries the content/observation split most visibly: a published version's content is frozen,
/// while the platform keeps recording what it observes about that version's artifact. Both properties matter
/// and they pull in opposite directions — a pin is only meaningful if the content cannot move, and the prober
/// is only useful if it can write to exactly the versions something is pinned to.
/// </summary>
[TestClass]
public class BlueprintTests
{
    private static QualifiedName Name(string name = "rds-postgres") =>
        QualifiedName.In("lembos", name);

    private static BlueprintArtifactSource OciSource(string reference = "1.0.0") =>
        new OciSource("registry.example", "platform/rds-postgres", reference);

    private static ResourceBlueprint CreateBlueprint() =>
        new(Name(), BlueprintToolType.Terraform, Guid.CreateVersion7(), null, null);

    private static BlueprintVersion PublishVersion(Blueprint blueprint, string tag = "1.0.0") =>
        blueprint.PublishNewVersion(
            tag, OciSource(tag), new TerraformTool(version: "1.7.5"),
            inputs: null, outputs: null,
            pinnedDigest: null, description: null, publishedByUserId: null);

    private static BlueprintVersion DraftVersion(WorkloadBlueprint blueprint, string tag) =>
        blueprint.DraftNewVersion(
            tag, OciSource(tag), new TerraformTool(version: "1.7.5"), description: null, createdByUserId: null);

    // ── The tool it declares ──

    // Why: a blueprint moved from Terraform to OpenTofu by publishing an OpenTofu version went on saying Terraform on
    // its page and in the list, and its next draft started on Terraform again.
    [TestMethod]
    public void PublishingAVersionOnTheOtherModuleTool_MovesTheDeclaredTool()
    {
        // Given
        var blueprint = CreateBlueprint();
        PublishVersion(blueprint);

        // When
        blueprint.PublishNewVersion(
            "1.1.0", OciSource("1.1.0"), new OpenTofuTool(version: "1.13.9"),
            inputs: null, outputs: null, pinnedDigest: null, description: null, publishedByUserId: null);

        // Then
        Assert.AreEqual(BlueprintToolType.OpenTofu, blueprint.ToolType);
        Assert.IsTrue(blueprint.DomainEvents!.OfType<BlueprintToolTypeChangedDomainEvent>().Any(
            changed => changed is { OldToolType: "Terraform", NewToolType: "OpenTofu" }));
    }

    // Why: a chart and a module are not one artifact applied two ways; a blueprint changes between them only when its
    // author says so (ChangeToolType), never as a side effect of a publish.
    [TestMethod]
    public void PublishingAChartVersionOfAModuleBlueprint_LeavesTheDeclaredTool()
    {
        // Given
        var blueprint = CreateBlueprint();

        // When
        blueprint.PublishNewVersion(
            "1.0.0", OciSource(), new HelmTool(version: "3.22.1"),
            inputs: null, outputs: null, pinnedDigest: null, description: null, publishedByUserId: null);

        // Then
        Assert.AreEqual(BlueprintToolType.Terraform, blueprint.ToolType);
    }

    // ── Construction ──

    // Why: a retention asking for a snapshot first is refused against a version that cannot take one, when a spec is
    // published and when a teardown is asked for. Both read the answer here, so they cannot disagree.
    [TestMethod]
    public void AVersionCanBeToldToSnapshot_OnlyWhereAnInputReadsTheRetentionsAsk()
    {
        var reads = Declare.VersionOf(BlueprintType.Resource, Declare.Reads("final_snapshot", BlueprintVersion.SnapshotBeforeDestroy));
        var readsNot = Declare.VersionOf(BlueprintType.Resource, Declare.Reads("name", "resource.qualifiedName"));

        Assert.IsTrue(reads.ReadsSnapshotBeforeDestroy);
        Assert.IsFalse(readsNot.ReadsSnapshotBeforeDestroy);
    }

    [TestMethod]
    public void Constructor_StartsActiveWithNoVersions()
    {
        // Given / When
        var blueprint = CreateBlueprint();

        // Then
        Assert.AreEqual(BlueprintStatus.Active, blueprint.Status);
        Assert.IsEmpty(blueprint.Versions);
        Assert.IsNull(blueprint.LatestPublished);
        Assert.IsNotEmpty(blueprint.DomainEvents!.OfType<BlueprintCreatedDomainEvent>());
    }

    [TestMethod]
    public void ToRef_ProducesBlueprintTypeReference()
    {
        // Given
        var blueprint = CreateBlueprint();

        // When / Then
        Assert.AreEqual("blueprint", blueprint.ToRef().Type);
        Assert.AreEqual(blueprint.Id, blueprint.ToRef().Id);
    }

    // Why: the stored type and the class are two answers to what a blueprint is — the catalogue filters by one, and
    // what a draft may hold is decided by the other. A blueprint whose class disagreed with its type would be offered
    // as one thing and build another.
    [TestMethod]
    [DataRow(BlueprintType.Environment, typeof(EnvironmentBlueprint), typeof(EnvironmentBlueprintVersion))]
    [DataRow(BlueprintType.Component, typeof(ComponentBlueprint), typeof(ComponentBlueprintVersion))]
    [DataRow(BlueprintType.Resource, typeof(ResourceBlueprint), typeof(ResourceBlueprintVersion))]
    public void For_EachType_IsABlueprintOfThatType_DraftingItsOwnVersions(
        BlueprintType type,
        Type blueprintClass,
        Type versionClass)
    {
        // Given / When
        var blueprint = Blueprint.For(type, Name(), BlueprintToolType.Terraform, Guid.CreateVersion7(), null, null);
        var draft = blueprint.DraftNewVersion("1.0.0", copyFrom: null, description: null, createdByUserId: null);

        // Then
        Assert.AreEqual(type, blueprint.Type);
        Assert.IsInstanceOfType(blueprint, blueprintClass);
        Assert.IsInstanceOfType(draft, versionClass);
    }

    // ── Content immutability ──

    // Why: the guarantee the whole versioning model rests on. A instance pins a version id; if
    // the version behind that id can be re-pointed at a different artifact, the pin is meaningless
    // and the deployment is no longer reproducible.
    [TestMethod]
    public void UpdateSource_OnPublishedVersion_Throws()
    {
        // Given
        var blueprint = CreateBlueprint();
        var version = PublishVersion(blueprint);
        var original = version.Tool.Source;

        // When
        var repoint = () => blueprint.SaveDraftSourceUnchecked(version.Id, level: null, OciSource("malicious"), null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(repoint);
        Assert.AreEqual(original, version.Tool.Source);
    }

    // Why: this is what the Draft state buys. A version that were live the moment it was created
    // would have its broken artifact discovered by a deployment rather than by a probe — after the
    // intent had already been accepted.
    [TestMethod]
    public void DraftNewVersion_IsEditableAndNotYetSelectable()
    {
        // Given
        var blueprint = CreateBlueprint();

        // When
        var draft = blueprint.DraftNewVersion(
            "2.0.0", OciSource("2.0.0-rc1"), new TerraformTool(version: "1.7.5"), null, null);
        blueprint.SaveDraftSourceUnchecked(draft.Id, level: null, OciSource("2.0.0"), null);

        // Then
        Assert.AreEqual(VersionStatus.Draft, draft.Status);
        Assert.Contains("2.0.0", draft.Tool.Source!.ToString());
        Assert.IsNull(blueprint.LatestPublished);
    }

    // Why: content changes must move the hash, so "did this version actually change" is answerable
    // without comparing every field.
    [TestMethod]
    public void PublishNewVersion_WithDifferentSource_ProducesDifferentContentHash()
    {
        // Given
        var blueprint = CreateBlueprint();

        // When
        var first = PublishVersion(blueprint, "1.0.0");
        var second = PublishVersion(blueprint, "2.0.0");

        // Then
        Assert.AreNotEqual(first.ContentHash, second.ContentHash);
    }

    // ── Availability: observations stay writable after publish ──

    // Why: the counterpart to immutability. The availability prober's whole job is to probe
    // *published* versions — those are the ones something might be pinned to — so guarding this
    // the way content is guarded would make the prober useless.
    [TestMethod]
    public void RecordVersionAvailability_OnPublishedVersion_IsAllowedAndRaisesDispatchedEvent()
    {
        // Given
        var blueprint = CreateBlueprint();
        var version = PublishVersion(blueprint);
        blueprint.ClearDomainEvents();

        // When
        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.NotFound, "deleted upstream", null, DateTimeOffset.UtcNow);

        // Then
        Assert.AreEqual(BlueprintVersionAvailability.NotFound, version.AvailabilityStatus);
        var raised = blueprint.DomainEvents!
            .OfType<BlueprintVersionAvailabilityChangedDomainEvent>().Single();
        Assert.AreEqual("Available", raised.OldAvailability);
        Assert.AreEqual("NotFound", raised.NewAvailability);
    }

    // Why: reporting Available without a digest would defeat the point — there would be nothing
    // to compare a moved tag against on the next probe.
    [TestMethod]
    public void RecordVersionAvailability_ReportingAvailableWithoutDigest_Throws()
    {
        // Given
        var blueprint = CreateBlueprint();
        var version = PublishVersion(blueprint);

        // When
        var record = () => blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null, null, DateTimeOffset.UtcNow);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(record);
    }

    // Why: an unchanged probe result is the normal case — the prober runs constantly. Raising an
    // event every time would flood the audit trail and the message bus with non-events.
    [TestMethod]
    public void RecordVersionAvailability_WithUnchangedStatus_RaisesNothing()
    {
        // Given
        var blueprint = CreateBlueprint();
        var version = PublishVersion(blueprint);
        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null, "sha256:abc", DateTimeOffset.UtcNow);
        blueprint.ClearDomainEvents();

        // When
        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null, "sha256:abc", DateTimeOffset.UtcNow);

        // Then
        Assert.IsEmpty(blueprint.DomainEvents ?? []);
    }

    // Why: a pinned digest that no longer matches what the registry serves means the tag moved
    // under a version meant to be immutable — a supply-chain signal, and the reason pinning a
    // digest is offered at all.
    [TestMethod]
    public void HasDigestMismatch_WhenResolvedDigestDiffersFromPinned_IsTrue()
    {
        // Given
        var blueprint = CreateBlueprint();
        var version = blueprint.PublishNewVersion(
            "1.0.0", OciSource(), new TerraformTool(version: "1.7.5"),
            null, null, pinnedDigest: "sha256:expected", description: null, publishedByUserId: null);

        // When
        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.DigestMismatch, "tag moved",
            "sha256:actual", DateTimeOffset.UtcNow);

        // Then
        Assert.IsTrue(version.HasDigestMismatch);
    }

    [TestMethod]
    public void HasDigestMismatch_WhenPinnedDigestMatches_IsFalse()
    {
        // Given
        var blueprint = CreateBlueprint();
        var version = blueprint.PublishNewVersion(
            "1.0.0", OciSource(), new TerraformTool(version: "1.7.5"),
            null, null, pinnedDigest: "sha256:same", description: null, publishedByUserId: null);

        // When
        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.Available, null, "sha256:same", DateTimeOffset.UtcNow);

        // Then
        Assert.IsFalse(version.HasDigestMismatch);
    }

    // ── IsRunnable vs IsResolvable ──

    // Why: these answer different questions and conflating them would make an upstream outage
    // look like a governance decision. Resolvable means permitted; runnable means the artifact is
    // actually there.
    [TestMethod]
    public void PublishedVersionWhoseArtifactWentMissing_IsResolvableButNotRunnable()
    {
        // Given
        var blueprint = CreateBlueprint();
        var version = PublishVersion(blueprint);
        blueprint.RecordVersionAvailability(
            version.Id, BlueprintVersionAvailability.NotFound, "deleted upstream", null, DateTimeOffset.UtcNow);

        // Then
        Assert.IsTrue(version.IsResolvable);
        Assert.IsFalse(version.IsRunnable);
        Assert.IsNull(blueprint.LatestRunnable);
    }

    // Why: LatestRunnable is what placement resolves to. Handing out a version whose artifact has
    // vanished would fail at execution time, after the intent was already accepted — so
    // unavailable versions must be excluded even though they remain permitted.
    [TestMethod]
    public void LatestRunnable_SkipsVersionsWhoseArtifactIsMissing()
    {
        // Given
        var blueprint = CreateBlueprint();
        var older = PublishVersion(blueprint, "1.0.0");
        var newer = PublishVersion(blueprint, "2.0.0");

        blueprint.RecordVersionAvailability(
            older.Id, BlueprintVersionAvailability.Available, null, "sha256:a", DateTimeOffset.UtcNow);
        blueprint.RecordVersionAvailability(
            newer.Id, BlueprintVersionAvailability.NotFound, "deleted upstream", null, DateTimeOffset.UtcNow);

        // Then — LatestPublished still prefers the newer one, LatestRunnable does not
        Assert.AreEqual(newer, blueprint.LatestPublished);
        Assert.AreEqual(older, blueprint.LatestRunnable);
    }

    // Why: every timestamp on a version comes from DateTimeOffset.UtcNow, whose resolution is the system
    // timer rather than the clock's nominal precision. Versions published inside one tick share a PublishedAt
    // exactly, and ordering by it alone is a stable sort over equal keys — which returns whichever was added
    // first, so the oldest wins. A scripted import would then resolve the platform to the version it
    // superseded, and nothing about the result looks wrong. Sequence is the tie-break that decides it.
    //
    // The identifier cannot stand in for the order. Guid.CreateVersion7 sorts on a millisecond timestamp and
    // fills the rest with randomness — .NET implements none of the spec's optional monotonic counters — so
    // ids minted in one millisecond order at random, which is the same millisecond the timestamps tied in.
    //
    // What this pins is the tie-break's existence and direction, not the tie: whether two publishes land in
    // one tick depends on the machine, so asserting they do would be a test that passes on timing. The
    // seeder suite covers the outcome end to end, where the sample publishes a real version history.
    [TestMethod]
    public void AddingAVersion_NumbersItAfterItsSiblings()
    {
        // Given — published back to back, which is what a scripted import does
        var blueprint = CreateBlueprint();
        var older = PublishVersion(blueprint, "1.0.0");
        var newer = PublishVersion(blueprint, "2.0.0");

        blueprint.RecordVersionAvailability(
            older.Id, BlueprintVersionAvailability.Available, null, "sha256:a", DateTimeOffset.UtcNow);
        blueprint.RecordVersionAvailability(
            newer.Id, BlueprintVersionAvailability.Available, null, "sha256:b", DateTimeOffset.UtcNow);

        // Then — the order is recorded rather than inferred, and both selectors read it the same way
        Assert.AreEqual(1, older.Sequence);
        Assert.AreEqual(2, newer.Sequence);
        Assert.AreEqual(newer, blueprint.LatestRunnable);
        Assert.AreEqual(newer, blueprint.LatestPublished);
    }

    // Why: a draft is a sibling like any other and consumes a number. If sequences were assigned only on
    // publish, an unpublished draft sitting between two published versions would leave two of them sharing
    // one number — which is the tie again, reintroduced by the thing meant to break it.
    [TestMethod]
    public void AddingAVersion_NumbersDraftsAndPublishedVersionsAlike()
    {
        // Given
        var blueprint = CreateBlueprint();
        var first = PublishVersion(blueprint, "1.0.0");
        var draft = DraftVersion(blueprint, "2.0.0-rc.1");
        var third = PublishVersion(blueprint, "2.0.0");

        // Then
        Assert.AreEqual(1, first.Sequence);
        Assert.AreEqual(2, draft.Sequence);
        Assert.AreEqual(3, third.Sequence);
    }

    // ── Generated execution targets ──

    // Why: a blueprint that creates a cluster is how new capacity appears. The template is now its
    // own value object rather than four loose nullable strings on the tool, so
    // ── Lifecycle ──

    // Why: deprecating a blueprint must not break existing pins — a deprecated version stays
    // resolvable — but nothing new should choose any version of it.
    [TestMethod]
    public void Deprecate_DeprecatesEveryPublishedVersionButLeavesThemResolvable()
    {
        // Given
        var blueprint = CreateBlueprint();
        var version = PublishVersion(blueprint);

        // When
        blueprint.Deprecate("superseded by aurora-postgres", null);

        // Then
        Assert.AreEqual(VersionStatus.Deprecated, version.Status);
        Assert.IsTrue(version.IsResolvable);
        Assert.IsNull(blueprint.LatestPublished);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void Deprecate_WithoutReason_Throws(string reason)
    {
        // Given
        var blueprint = CreateBlueprint();

        // When
        var deprecate = () => blueprint.Deprecate(reason, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(deprecate);
    }

    [TestMethod]
    public void PublishNewVersion_WhenArchived_Throws()
    {
        // Given
        var blueprint = CreateBlueprint();
        blueprint.Archive("retired", null);

        // When
        var publish = () => PublishVersion(blueprint);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(publish);
    }

    // Why: restoring says the blueprint may be used again; it does not assert that every version
    // deprecated along the way is trustworthy. Silently republishing them would resurrect the very
    // version someone deprecated for cause.
    [TestMethod]
    public void Restore_LeavesPreviouslyDeprecatedVersionsDeprecated()
    {
        // Given
        var blueprint = CreateBlueprint();
        var version = PublishVersion(blueprint);
        blueprint.Deprecate("mistake", null);

        // When
        blueprint.Restore(null);

        // Then
        Assert.AreEqual(BlueprintStatus.Active, blueprint.Status);
        Assert.AreEqual(VersionStatus.Deprecated, version.Status);
        Assert.IsNull(blueprint.LatestPublished);
    }

    [TestMethod]
    public void Restore_WhenAlreadyActive_Throws()
    {
        // Given
        var blueprint = CreateBlueprint();

        // When
        var restore = () => blueprint.Restore(null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(restore);
    }

    // Why: a duplicate version tag would make a pin ambiguous, and the ambiguity would only
    // surface at resolution time — far from the cause.
    [TestMethod]
    public void PublishNewVersion_WithDuplicateTag_Throws()
    {
        // Given
        var blueprint = CreateBlueprint();
        PublishVersion(blueprint, "1.0.0");

        // When
        var publishAgain = () => PublishVersion(blueprint, "1.0.0");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(publishAgain);
    }
}
