using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Tests.Versioning;

/// <summary>
/// Discarding a draft removes it; taking a published version out of service withdraws it. The two
/// are different acts and the asymmetry is the whole design.
/// <para>
/// A draft was never published, so nothing can have pinned it and removing one breaks no pin. A
/// published version may be resolved through, which is why it is withdrawn instead — the row and
/// its reason stay.
/// </para>
/// </summary>
[TestClass]
public class RemoveDraftTests
{
    private sealed class FakeActor : Entity;

    private sealed class FakeGroup : Entity;

    private sealed class FakeVersion(Guid ownerEntityId, string versionTag)
        : VersionEntity(ownerEntityId, versionTag, contentHash: null, description: null, createdById: null);

    private sealed class FakeVersionedEntity : PublishableEntity<FakeActor, FakeGroup, FakeVersion>
    {
        public FakeVersionedEntity()
            : base(Guid.CreateVersion7(), createdById: null) => Id = Guid.CreateVersion7();

        public FakeVersion AddDraft(string versionTag) =>
            AddVersion(new FakeVersion(Id, versionTag), publishImmediately: false, actingUserId: null);

        public FakeVersion AddPublished(string versionTag) =>
            AddVersion(new FakeVersion(Id, versionTag), publishImmediately: true, actingUserId: null);

        public void Discard(Guid revisionId) => RemoveDraft(revisionId, modifiedByUserId: null);
    }

    // Why: the reason this exists at all. AddVersion refuses a duplicate tag whatever the existing
    // version's status is, so withdrawing an abandoned draft would reserve its tag permanently —
    // draft 1.4.0, change your mind, and 1.4.0 could never be published. Removal is what frees it,
    // and an editor whose shape is "draft it, see what it breaks, change it" walks this path
    // constantly rather than rarely.
    [TestMethod]
    public void ATagFreedByDiscardingADraft_CanBeUsedAgain()
    {
        // Given
        var entity = new FakeVersionedEntity();
        var draft = entity.AddDraft("1.4.0");

        // When
        entity.Discard(draft.Id);
        var republished = entity.AddPublished("1.4.0");

        // Then
        Assert.IsEmpty(entity.Versions.Where(version => version.Id == draft.Id));
        Assert.AreEqual("1.4.0", republished.VersionTag);
        Assert.AreEqual(VersionStatus.Published, republished.Status);
    }

    // Why: the asymmetry. Something may already resolve through a published version, so removing
    // one would break a pin silently — which is exactly what withdrawal exists to avoid doing.
    [TestMethod]
    public void APublishedRevision_CannotBeDiscarded()
    {
        // Given
        var entity = new FakeVersionedEntity();
        var published = entity.AddPublished("1.0.0");

        // When
        var discard = () => entity.Discard(published.Id);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(discard);
        Assert.HasCount(1, entity.Versions);
    }

    // Why: deprecated is still resolvable — anything already pinned to it must keep working — so it
    // is no more removable than a published one. Treating "not published" as one bucket would let
    // this through.
    [TestMethod]
    public void ADeprecatedRevision_CannotBeDiscarded()
    {
        // Given
        var entity = new FakeVersionedEntity();
        var published = entity.AddPublished("1.0.0");
        entity.DeprecateVersion(published.Id, "superseded", null);

        // When
        var discard = () => entity.Discard(published.Id);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(discard);
        Assert.HasCount(1, entity.Versions);
    }

    // Why: a withdrawn version is out of service but its row is the record of that decision, and a
    // reason is attached to it. Removing one would erase the explanation.
    [TestMethod]
    public void AWithdrawnRevision_CannotBeDiscarded()
    {
        // Given
        var entity = new FakeVersionedEntity();
        var published = entity.AddPublished("1.0.0");
        entity.WithdrawVersion(published.Id, "cve", null);

        // When
        var discard = () => entity.Discard(published.Id);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(discard);
    }

    // Why: the invariant that matters is that no two *live* versions share a sequence, since it is
    // the tie-break for "which is latest" when timestamps land in the same tick. Discarding a middle
    // version is the case that would break it: assigned from a count, [1,2,3] minus 2 would give
    // the next version 3, which a live sibling already holds, and "which came first" would answer
    // wrongly for two different versions. Assigned from the highest sibling, it does not.
    [TestMethod]
    public void DiscardingAMiddleDraft_DoesNotCollideWithALiveSequence()
    {
        // Given
        var entity = new FakeVersionedEntity();
        entity.AddPublished("1.0.0");
        var middle = entity.AddDraft("1.1.0");
        entity.AddPublished("1.2.0");

        // When
        entity.Discard(middle.Id);
        var next = entity.AddDraft("1.3.0");

        // Then
        Assert.AreEqual(4, next.Sequence);

        var sequences = entity.Versions.Select(version => version.Sequence).ToList();
        Assert.HasCount(sequences.Count, sequences.Distinct(), "live sequences must be unique");
    }

    // Why: worth pinning because it is the honest scope of the rule rather than a stronger claim.
    // Discarding the *highest* version does free its number for reuse — max-of-siblings drops back
    // — and that is harmless: nothing live holds it, so no comparison is made ambiguous. The rule is
    // "no two live versions share a sequence", not "a number is never issued twice over time".
    [TestMethod]
    public void DiscardingTheHighestDraft_FreesItsSequenceForReuse()
    {
        // Given
        var entity = new FakeVersionedEntity();
        entity.AddPublished("1.0.0");
        var highest = entity.AddDraft("1.1.0");

        // When
        entity.Discard(highest.Id);
        var next = entity.AddDraft("1.2.0");

        // Then
        Assert.AreEqual(2, highest.Sequence);
        Assert.AreEqual(2, next.Sequence);
    }

    // Why: a caller naming a version that is not there is referring to something that does not
    // exist, which is a different answer from a refusal — and the message should say so.
    [TestMethod]
    public void DiscardingARevisionThatIsNotThere_Throws()
    {
        // Given
        var entity = new FakeVersionedEntity();

        // When
        var discard = () => entity.Discard(Guid.CreateVersion7());

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(discard);
    }
}
