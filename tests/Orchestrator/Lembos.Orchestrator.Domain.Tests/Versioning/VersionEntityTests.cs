using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Tests.Versioning;

/// <summary>
/// VersionEntity is the immutable half of every versioned building block. The
/// property under test throughout is the content/observation split: content is
/// writable only while Draft, observations stay writable forever. Getting that
/// wrong is what previously let a published blueprint version have its artifact
/// source rewritten underneath anything already pinned to it.
/// </summary>
[TestClass]
public class VersionEntityTests
{
    /// <summary>
    /// Stands in for a real version. <c>Body</c> is content (guarded);
    /// <c>LastProbeResult</c> is an observation about the version (never
    /// guarded) — the two types of field a real version carries.
    /// </summary>
    private sealed class FakeVersion : VersionEntity
    {
        public string? Body { get; private set; }
        public string? LastProbeResult { get; private set; }

        public FakeVersion(Guid ownerEntityId, string versionTag, string? body = null, Guid? createdById = null)
            : base(ownerEntityId, versionTag, contentHash: null, description: null, createdById)
        {
            Body = body;
        }

        public void SetBody(string body)
        {
            EnsureContentMutable();
            Body = body;
            SetContentHash($"hash:{body.Length}");
        }

        public void RecordProbe(string result) => LastProbeResult = result;
    }

    private static FakeVersion CreateDraft(string versionTag = "1.0.0") =>
        new(Guid.CreateVersion7(), versionTag, body: "original");

    private static FakeVersion CreatePublished(string versionTag = "1.0.0")
    {
        var version = CreateDraft(versionTag);
        version.Publish(Guid.CreateVersion7());
        return version;
    }

    // ── Construction ──

    // Why: a version must begin mutable. Starting Published would make the
    // draft phase unreachable and there would be no point at which content
    // could be assembled before being frozen.
    [TestMethod]
    public void Constructor_StartsAsDraft()
    {
        // Given / When
        var version = CreateDraft();

        // Then
        Assert.AreEqual(VersionStatus.Draft, version.Status);
        Assert.IsNull(version.PublishedAt);
        Assert.IsFalse(version.IsResolvable);
        Assert.IsFalse(version.IsPreferred);
    }

    [TestMethod]
    public void Constructor_WithEmptyOwnerEntityId_Throws()
    {
        // Given / When
        var construct = () => new FakeVersion(Guid.Empty, "1.0.0");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void Constructor_WithBlankVersionTag_Throws(string versionTag)
    {
        // Given / When
        var construct = () => new FakeVersion(Guid.CreateVersion7(), versionTag);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // ── Immutability after publish ──

    // Why: this is the single most important guarantee in the versioning model.
    // A instance pins a version id; if the content behind that id can change,
    // the pin means nothing and a deployment is no longer reproducible.
    [TestMethod]
    public void SetBody_AfterPublish_Throws()
    {
        // Given
        var version = CreatePublished();

        // When
        var mutate = () => version.SetBody("rewritten");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(mutate);
        Assert.AreEqual("original", version.Body);
    }

    [TestMethod]
    public void SetBody_WhileDraft_IsAllowedAndSetsContentHash()
    {
        // Given
        var version = CreateDraft();

        // When
        version.SetBody("assembled");

        // Then
        Assert.AreEqual("assembled", version.Body);
        Assert.AreEqual("hash:9", version.ContentHash);
    }

    // Why: content is frozen but observations about the artifact are not. The
    // availability probe writes to a published blueprint version on every run —
    // if EnsureContentMutable guarded that too, the probe could never record a
    // result for the versions that matter.
    [TestMethod]
    public void RecordProbe_AfterPublish_IsAllowed()
    {
        // Given
        var version = CreatePublished();

        // When
        version.RecordProbe("available");

        // Then
        Assert.AreEqual("available", version.LastProbeResult);
    }

    // Why: Description is metadata, not content — correcting a typo in it must
    // not require publishing a whole new version.
    [TestMethod]
    public void UpdateDescription_AfterPublish_IsAllowed()
    {
        // Given
        var version = CreatePublished();

        // When
        version.UpdateDescription("clarified");

        // Then
        Assert.AreEqual("clarified", version.Description);
    }

    // ── Status machine ──

    [TestMethod]
    public void Publish_SetsPublishedMetadata()
    {
        // Given
        var version = CreateDraft();
        var publisher = Guid.CreateVersion7();

        // When
        version.Publish(publisher);

        // Then
        Assert.AreEqual(VersionStatus.Published, version.Status);
        Assert.AreEqual(publisher, version.PublishedById);
        Assert.IsNotNull(version.PublishedAt);
        Assert.IsTrue(version.IsResolvable);
        Assert.IsTrue(version.IsPreferred);
    }

    [TestMethod]
    public void Publish_WhenAlreadyPublished_Throws()
    {
        // Given
        var version = CreatePublished();

        // When
        var publishAgain = () => version.Publish(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(publishAgain);
    }

    // Why: deprecation is a statement about a published fact. Deprecating a
    // draft is meaningless — nothing could have pinned it yet, so it should be
    // withdrawn (abandoned) instead.
    [TestMethod]
    public void Deprecate_WhileDraft_Throws()
    {
        // Given
        var version = CreateDraft();

        // When
        var deprecate = () => version.Deprecate("superseded");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(deprecate);
    }

    // Why: the reason is what makes the audit entry useful. A deprecation with
    // no stated cause tells a future reader nothing.
    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void Deprecate_WithoutReason_Throws(string reason)
    {
        // Given
        var version = CreatePublished();

        // When
        var deprecate = () => version.Deprecate(reason);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(deprecate);
    }

    // Why: the Deprecated/Withdrawn distinction is load-bearing. Deprecated
    // stays resolvable so existing pins keep working; only Withdrawn breaks
    // them. If Deprecated were unresolvable, deprecating a version would be an
    // outage.
    [TestMethod]
    public void Deprecate_LeavesRevisionResolvableButNotPreferred()
    {
        // Given
        var version = CreatePublished();

        // When
        version.Deprecate("superseded by 2.0.0");

        // Then
        Assert.AreEqual(VersionStatus.Deprecated, version.Status);
        Assert.IsTrue(version.IsResolvable);
        Assert.IsFalse(version.IsPreferred);
        Assert.AreEqual("superseded by 2.0.0", version.DeprecationReason);
    }

    [TestMethod]
    public void Withdraw_MakesRevisionUnresolvable()
    {
        // Given
        var version = CreatePublished();

        // When
        version.Withdraw("contains a leaked credential");

        // Then
        Assert.AreEqual(VersionStatus.Withdrawn, version.Status);
        Assert.IsFalse(version.IsResolvable);
        Assert.IsFalse(version.IsPreferred);
        Assert.AreEqual("contains a leaked credential", version.WithdrawalReason);
    }

    // Why: withdrawing an unpublished draft is how a half-assembled version is
    // abandoned. Blocking it would leave dead drafts with no terminal state.
    [TestMethod]
    public void Withdraw_WhileDraft_IsAllowed()
    {
        // Given
        var version = CreateDraft();

        // When
        version.Withdraw("abandoned");

        // Then
        Assert.AreEqual(VersionStatus.Withdrawn, version.Status);
    }

    [TestMethod]
    public void Withdraw_WhenAlreadyWithdrawn_Throws()
    {
        // Given
        var version = CreatePublished();
        version.Withdraw("first");

        // When
        var withdrawAgain = () => version.Withdraw("second");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(withdrawAgain);
    }

    [TestMethod]
    public void Reactivate_FromDeprecated_ReturnsToPublishedAndClearsReason()
    {
        // Given
        var version = CreatePublished();
        version.Deprecate("premature");

        // When
        version.Reactivate();

        // Then
        Assert.AreEqual(VersionStatus.Published, version.Status);
        Assert.IsNull(version.DeprecationReason);
        Assert.IsTrue(version.IsPreferred);
    }

    [TestMethod]
    public void Reactivate_FromWithdrawn_ReturnsToPublishedAndClearsReason()
    {
        // Given
        var version = CreatePublished();
        version.Withdraw("mistake");

        // When
        version.Reactivate();

        // Then
        Assert.AreEqual(VersionStatus.Published, version.Status);
        Assert.IsNull(version.WithdrawalReason);
    }

    // Why: Reactivate goes to Published, never back to Draft. Returning to
    // Draft would re-open content that has already been published and possibly
    // pinned — the exact hole the immutability guarantee closes.
    [TestMethod]
    public void Reactivate_DoesNotReopenContentForEditing()
    {
        // Given
        var version = CreatePublished();
        version.Deprecate("premature");

        // When
        version.Reactivate();
        var mutate = () => version.SetBody("rewritten");

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(mutate);
    }

    [TestMethod]
    public void Reactivate_WhenDraft_Throws()
    {
        // Given
        var version = CreateDraft();

        // When
        var reactivate = version.Reactivate;

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(reactivate);
    }

    [TestMethod]
    public void Reactivate_WhenPublished_Throws()
    {
        // Given
        var version = CreatePublished();

        // When
        var reactivate = version.Reactivate;

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(reactivate);
    }
}
