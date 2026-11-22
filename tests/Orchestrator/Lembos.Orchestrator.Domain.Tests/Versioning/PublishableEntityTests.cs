using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Tests.Versioning;

/// <summary>
/// VersionedEntity is the logical half of a versioned building block. What it
/// owns that a version cannot is the invariants spanning the whole set: unique
/// version tags, which version is the default choice, and whether the entity
/// is still accepting new versions at all.
/// </summary>
[TestClass]
public class PublishableEntityTests
{
    private sealed class FakeActor : Entity;

    private sealed class FakeGroup : Entity;

    private sealed class FakeVersion(Guid ownerEntityId, string versionTag)
        : VersionEntity(ownerEntityId, versionTag, contentHash: null, description: null, createdById: null);

    /// <summary>
    /// Stands in for a real versioned aggregate. Records which hooks fired so
    /// the tests can assert that subclasses get the callbacks they need to raise
    /// their own domain events — the base raises none itself.
    /// </summary>
    private sealed class FakeVersionedEntity : PublishableEntity<FakeActor, FakeGroup, FakeVersion>
    {
        public List<string> PublishedHookCalls { get; } = [];
        public List<string> StatusChangedHookCalls { get; } = [];
        public bool IsSealed { get; private set; }

        public FakeVersionedEntity(Guid ownerId)
            : base(ownerId, createdById: null)
        {
            Id = Guid.CreateVersion7();
        }

        public FakeVersion AddDraft(string versionTag) =>
            AddVersion(new FakeVersion(Id, versionTag), publishImmediately: false, actingUserId: null);

        public FakeVersion AddPublished(string versionTag) =>
            AddVersion(new FakeVersion(Id, versionTag), publishImmediately: true, actingUserId: null);

        public FakeVersion AddForeignRevision(string versionTag) =>
            AddVersion(new FakeVersion(Guid.CreateVersion7(), versionTag), publishImmediately: false, actingUserId: null);

        public void Seal() => IsSealed = true;

        public void DeprecateEverything(string reason) => DeprecateAllPublishedVersions(reason);

        protected override void OnVersionPublished(FakeVersion version) =>
            PublishedHookCalls.Add(version.VersionTag);

        protected override void OnVersionStatusChanged(FakeVersion version, VersionStatus previousStatus) =>
            StatusChangedHookCalls.Add($"{version.VersionTag}:{previousStatus}->{version.Status}");

        protected override void EnsureAcceptingNewVersions()
        {
            if (IsSealed)
                throw new OrchestratorDomainException("Sealed; no new versions.");
        }

        protected override string DescribeSelf() => "fake-entity";
    }

    private static FakeVersionedEntity Create() => new(Guid.CreateVersion7());

    // ── Adding versions ──

    // Why: a version tag is how a human and a manifest refer to a version. Two
    // versions sharing a tag would make that reference ambiguous, and the
    // ambiguity would only surface at resolution time, far from the cause.
    [TestMethod]
    public void AddVersion_WithDuplicateVersionTag_Throws()
    {
        // Given
        var entity = Create();
        entity.AddPublished("1.0.0");

        // When
        var addDuplicate = () => entity.AddPublished("1.0.0");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(addDuplicate);
        Assert.HasCount(1, entity.Versions);
    }

    // Why: tags are matched case-insensitively, so "V1" and "v1" are the same
    // version. Treating them as distinct would let two versions coexist that a
    // reader would read as one.
    [TestMethod]
    public void AddVersion_WithDuplicateVersionTagDifferingOnlyInCase_Throws()
    {
        // Given
        var entity = Create();
        entity.AddPublished("V1.0.0");

        // When
        var addDuplicate = () => entity.AddPublished("v1.0.0");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(addDuplicate);
    }

    // Why: a version carries its owner's id, and AddVersion is the only place
    // that can catch a mismatch. Accepting a foreign version would produce a
    // child whose OwnerEntityId contradicts the parent it is stored under.
    [TestMethod]
    public void AddVersion_WithRevisionBelongingToAnotherEntity_Throws()
    {
        // Given
        var entity = Create();

        // When
        var addForeign = () => entity.AddForeignRevision("1.0.0");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(addForeign);
        Assert.IsEmpty(entity.Versions);
    }

    // Why: EnsureAcceptingNewVersions is the hook an archived or deprecated
    // aggregate uses to refuse new versions. If the base ignored it, an archived
    // blueprint could still gain versions.
    [TestMethod]
    public void AddVersion_WhenSubclassRefuses_Throws()
    {
        // Given
        var entity = Create();
        entity.Seal();

        // When
        var add = () => entity.AddPublished("1.0.0");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(add);
    }

    [TestMethod]
    public void AddVersion_WithPublishImmediately_PublishesAndBumpsVersion()
    {
        // Given
        var entity = Create();
        var tokenBefore = entity.ConcurrencyToken;

        // When
        var version = entity.AddPublished("1.0.0");

        // Then
        Assert.AreEqual(VersionStatus.Published, version.Status);
        Assert.AreEqual(tokenBefore + 1, entity.ConcurrencyToken);
    }

    // Why: the publish hook is how a subclass raises its own
    // "version published" domain event. A draft has not been published, so
    // firing the hook for it would put a false event in the audit trail.
    [TestMethod]
    public void AddVersion_AsDraft_DoesNotFirePublishedHook()
    {
        // Given
        var entity = Create();

        // When
        entity.AddDraft("1.0.0");

        // Then
        Assert.IsEmpty(entity.PublishedHookCalls);
    }

    [TestMethod]
    public void AddVersion_PublishedImmediately_FiresPublishedHook()
    {
        // Given
        var entity = Create();

        // When
        entity.AddPublished("1.0.0");

        // Then
        Assert.AreSequenceEqual(["1.0.0"], entity.PublishedHookCalls);
    }

    // ── LatestPublished ──

    // Why: this is what a new instance pins by default. It must skip drafts —
    // pinning unpublished content would defeat the draft phase entirely.
    [TestMethod]
    public void LatestPublished_IgnoresDrafts()
    {
        // Given
        var entity = Create();
        entity.AddPublished("1.0.0");
        entity.AddDraft("2.0.0");

        // When
        var latest = entity.LatestPublished;

        // Then
        Assert.AreEqual("1.0.0", latest!.VersionTag);
    }

    // Why: a deprecated version stays resolvable for existing pins but must
    // never be handed out as the default for something new — that is the whole
    // operational meaning of deprecation.
    [TestMethod]
    public void LatestPublished_IgnoresDeprecatedRevisions()
    {
        // Given
        var entity = Create();
        var first = entity.AddPublished("1.0.0");
        entity.AddPublished("2.0.0");
        entity.DeprecateVersion(entity.FindVersion("2.0.0")!.Id, "regression", modifiedByUserId: null);

        // When
        var latest = entity.LatestPublished;

        // Then
        Assert.AreEqual(first.VersionTag, latest!.VersionTag);
    }

    [TestMethod]
    public void LatestPublished_WithNoPublishedRevisions_ReturnsNull()
    {
        // Given
        var entity = Create();
        entity.AddDraft("1.0.0");

        // When / Then
        Assert.IsNull(entity.LatestPublished);
    }

    // ── Status transitions routed through the root ──

    // Why: transitions go through the root so it can Touch (bumping the
    // concurrency token) and fire the hook. Calling Deprecate on the version
    // directly would change state without either, leaving a concurrent writer
    // unaware anything happened.
    [TestMethod]
    public void DeprecateVersion_BumpsEntityVersionAndFiresStatusHook()
    {
        // Given
        var entity = Create();
        var version = entity.AddPublished("1.0.0");
        var tokenBefore = entity.ConcurrencyToken;

        // When
        entity.DeprecateVersion(version.Id, "superseded", modifiedByUserId: null);

        // Then
        Assert.AreEqual(tokenBefore + 1, entity.ConcurrencyToken);
        CollectionAssert.Contains(entity.StatusChangedHookCalls, "1.0.0:Published->Deprecated");
    }

    [TestMethod]
    public void PublishVersion_FiresBothPublishedAndStatusHooks()
    {
        // Given
        var entity = Create();
        var version = entity.AddDraft("1.0.0");

        // When
        entity.PublishVersion(version.Id, modifiedByUserId: null);

        // Then
        Assert.AreSequenceEqual(["1.0.0"], entity.PublishedHookCalls);
        CollectionAssert.Contains(entity.StatusChangedHookCalls, "1.0.0:Draft->Published");
    }

    [TestMethod]
    public void WithdrawRevision_FiresStatusHook()
    {
        // Given
        var entity = Create();
        var version = entity.AddPublished("1.0.0");

        // When
        entity.WithdrawVersion(version.Id, "leaked credential", modifiedByUserId: null);

        // Then
        CollectionAssert.Contains(entity.StatusChangedHookCalls, "1.0.0:Published->Withdrawn");
    }

    [TestMethod]
    public void ReactivateRevision_FiresStatusHook()
    {
        // Given
        var entity = Create();
        var version = entity.AddPublished("1.0.0");
        entity.DeprecateVersion(version.Id, "premature", modifiedByUserId: null);

        // When
        entity.ReactivateVersion(version.Id, modifiedByUserId: null);

        // Then
        CollectionAssert.Contains(entity.StatusChangedHookCalls, "1.0.0:Deprecated->Published");
    }

    // Why: an unknown version id is a caller error, not something to ignore.
    // Silently doing nothing would make a failed deprecation look successful.
    [TestMethod]
    public void DeprecateVersion_WithUnknownId_Throws()
    {
        // Given
        var entity = Create();

        // When
        var deprecate = () => entity.DeprecateVersion(Guid.CreateVersion7(), "reason", modifiedByUserId: null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(deprecate);
    }

    // ── Bulk deprecation ──

    // Why: when a logical entity is deprecated, no version of it should still
    // look like a recommended choice. Drafts and already-withdrawn versions are
    // left alone — Deprecate is only legal from Published, so touching them
    // would throw.
    [TestMethod]
    public void DeprecateAllPublishedRevisions_AffectsOnlyPublishedOnes()
    {
        // Given
        var entity = Create();
        entity.AddPublished("1.0.0");
        entity.AddPublished("2.0.0");
        entity.AddDraft("3.0.0");
        var withdrawn = entity.AddPublished("0.9.0");
        entity.WithdrawVersion(withdrawn.Id, "bad build", modifiedByUserId: null);

        // When
        entity.DeprecateEverything("blueprint retired");

        // Then
        Assert.AreEqual(VersionStatus.Deprecated, entity.FindVersion("1.0.0")!.Status);
        Assert.AreEqual(VersionStatus.Deprecated, entity.FindVersion("2.0.0")!.Status);
        Assert.AreEqual(VersionStatus.Draft, entity.FindVersion("3.0.0")!.Status);
        Assert.AreEqual(VersionStatus.Withdrawn, entity.FindVersion("0.9.0")!.Status);
        Assert.IsNull(entity.LatestPublished);
    }

    // ── Lookup ──

    [TestMethod]
    public void FindRevision_ByTag_IsCaseInsensitive()
    {
        // Given
        var entity = Create();
        entity.AddPublished("V1.0.0");

        // When / Then
        Assert.IsNotNull(entity.FindVersion("v1.0.0"));
    }

    [TestMethod]
    public void FindRevision_WithUnknownTag_ReturnsNull()
    {
        // Given
        var entity = Create();

        // When / Then
        Assert.IsNull(entity.FindVersion("nope"));
    }
}
