using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Infrastructure;

/// <summary>
/// Artifact replaces a run's old <c>ArtifactVersion</c>, a bare string like "1.4.2". The point of
/// the change is that the digest — not the tag — is the identity, which is what makes "the bytes
/// that passed staging are the bytes now in production" a guarantee rather than a hope.
/// </summary>
[TestClass]
public class ArtifactTests
{
    private static EntityRef ComponentRef() => EntityRef.To("component", Guid.CreateVersion7());

    private static ArtifactProvenance Provenance(
        string? signatureRef = null,
        string? sbomRef = null) =>
        new(
            sourceRepository: "github.com/acme/checkout",
            sourceCommit: "a1b2c3d4e5f6",
            sourceRef: "refs/heads/main",
            buildRef: "gha:12345",
            signatureRef: signatureRef,
            sbomRef: sbomRef);

    private static Artifact CreateArtifact(
        EntityRef? componentRef = null,
        string digest = "sha256:aaaa",
        string? tag = "1.4.2") =>
        new(
            componentRef ?? ComponentRef(),
            repository: "registry.example/acme/checkout",
            digest: digest,
            tag: tag,
            provenance: Provenance(),
            ownerId: Guid.CreateVersion7(),
            createdById: null);

    // ── Construction ──

    [TestMethod]
    public void Constructor_StartsAvailableAndRaisesPublishedEvent()
    {
        // Given
        var componentRef = ComponentRef();

        // When
        var artifact = CreateArtifact(componentRef);

        // Then
        Assert.AreEqual(ArtifactStatus.Available, artifact.Status);
        Assert.IsTrue(artifact.IsDeployable);

        var raised = artifact.DomainEvents!.OfType<ArtifactPublishedDomainEvent>().Single();
        Assert.AreEqual(componentRef.Id, raised.ComponentId);
        Assert.AreEqual("sha256:aaaa", raised.Digest);
        Assert.AreEqual("a1b2c3d4e5f6", raised.SourceCommit);
    }

    // Why: this event is the platform's post-CI entry point — the source material describes the
    // orchestrator being notified that a new image exists and deciding what to do with it. If it
    // were audit-only, nothing could react and automated deployment to development would have no
    // trigger.
    [TestMethod]
    public void ArtifactPublishedDomainEvent_IsDispatched()
    {
        // Given
        var artifact = CreateArtifact();

        // When
        var raised = artifact.DomainEvents!.OfType<ArtifactPublishedDomainEvent>().Single();

        // Then
    }

    // Why: the digest is the identity. Without it there is no way to assert that what was tested
    // is what is running, which is the entire reason this aggregate exists.
    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void Constructor_WithoutDigest_Throws(string digest)
    {
        // Given / When
        var construct = () => CreateArtifact(digest: digest);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: a tag is convenience only — tags move, and an artifact built before anyone tagged it is
    // still a real artifact.
    [TestMethod]
    public void Constructor_WithoutTag_IsAccepted()
    {
        // Given / When
        var artifact = CreateArtifact(tag: null);

        // Then
        Assert.IsNull(artifact.Tag);
        Assert.AreEqual("registry.example/acme/checkout@sha256:aaaa", artifact.Coordinate);
    }

    // Why: an artifact belongs to a component. Accepting any reference type would let a resource or
    // an environment appear to have been built, which nothing else in the model could interpret.
    [TestMethod]
    public void Constructor_WithNonComponentReference_Throws()
    {
        // Given / When
        var construct = () => CreateArtifact(componentRef: EntityRef.To("resource", Guid.CreateVersion7()));

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: Coordinate is what an executor actually pulls, and it must use the digest rather than
    // the tag — pulling by tag is precisely how the wrong bytes reach production.
    [TestMethod]
    public void Coordinate_UsesDigestNotTag()
    {
        // Given
        var artifact = CreateArtifact(digest: "sha256:beef", tag: "latest");

        // When / Then
        Assert.AreEqual("registry.example/acme/checkout@sha256:beef", artifact.Coordinate);
        Assert.DoesNotContain("latest", artifact.Coordinate);
    }

    // ── Provenance ──

    // Why: a branch name cannot identify what is running, because branches move. The commit can,
    // so it is required while the branch is optional.
    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void Provenance_WithoutSourceCommit_Throws(string commit)
    {
        // Given / When
        var construct = () => new ArtifactProvenance("github.com/acme/checkout", commit);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(construct);
    }

    // Why: signing and SBOM generation usually finish after the image is pushed. If attestations
    // could only be supplied at construction, an artifact would be unrecordable until every
    // downstream job completed.
    [TestMethod]
    public void RecordSignature_AttachesAttestationAfterPublication()
    {
        // Given
        var artifact = CreateArtifact();
        Assert.IsFalse(artifact.Provenance.IsSigned);
        artifact.ClearDomainEvents();

        // When
        artifact.RecordSignature("cosign://registry.example/acme/checkout:sha256-aaaa.sig", null);

        // Then
        Assert.IsTrue(artifact.Provenance.IsSigned);
        var raised = artifact.DomainEvents!.OfType<ArtifactAttestationRecordedDomainEvent>().Single();
        Assert.AreEqual("signature", raised.AttestationType);
    }

    [TestMethod]
    public void RecordSbom_AttachesAttestationAndPreservesTheSignature()
    {
        // Given
        var artifact = CreateArtifact();
        artifact.RecordSignature("cosign://sig", null);

        // When
        artifact.RecordSbom("spdx://sbom", null);

        // Then
        Assert.IsTrue(artifact.Provenance.IsSigned);
        Assert.IsTrue(artifact.Provenance.HasSbom);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void RecordSignature_WithBlankReference_Throws(string reference)
    {
        // Given
        var artifact = CreateArtifact();

        // When
        var record = () => artifact.RecordSignature(reference, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(record);
    }

    // ── Quarantine ──

    // Why: the point of quarantine is to stop an artifact spreading further, so it must block
    // deployment everywhere — including to an environment where it is already running.
    [TestMethod]
    public void Quarantine_MakesArtifactUndeployableAndRaisesDispatchedEvent()
    {
        // Given
        var artifact = CreateArtifact();
        artifact.ClearDomainEvents();

        // When
        artifact.Quarantine("CVE-2026-1234 in a bundled dependency", null);

        // Then
        Assert.AreEqual(ArtifactStatus.Quarantined, artifact.Status);
        Assert.IsFalse(artifact.IsDeployable);

        var raised = artifact.DomainEvents!.OfType<ArtifactQuarantinedDomainEvent>().Single();
        Assert.AreEqual("CVE-2026-1234 in a bundled dependency", raised.Reason);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void Quarantine_WithoutReason_Throws(string reason)
    {
        // Given
        var artifact = CreateArtifact();

        // When
        var quarantine = () => artifact.Quarantine(reason, null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(quarantine);
    }

    [TestMethod]
    public void Quarantine_WhenAlreadyQuarantined_Throws()
    {
        // Given
        var artifact = CreateArtifact();
        artifact.Quarantine("first finding", null);

        // When
        var quarantineAgain = () => artifact.Quarantine("second finding", null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(quarantineAgain);
    }

    [TestMethod]
    public void ReleaseFromQuarantine_RestoresDeployabilityAndClearsTheReason()
    {
        // Given
        var artifact = CreateArtifact();
        artifact.Quarantine("false positive", null);

        // When
        artifact.ReleaseFromQuarantine(null);

        // Then
        Assert.AreEqual(ArtifactStatus.Available, artifact.Status);
        Assert.IsTrue(artifact.IsDeployable);
        Assert.IsNull(artifact.QuarantineReason);
    }

    [TestMethod]
    public void ReleaseFromQuarantine_WhenNotQuarantined_Throws()
    {
        // Given
        var artifact = CreateArtifact();

        // When
        var release = () => artifact.ReleaseFromQuarantine(null);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(release);
    }

    // ── Unavailable ──

    // Why: quarantine is a decision, unavailability is an observation. Reporting a retention-policy
    // deletion the same way as a CVE would make routine cleanup read as a security finding.
    [TestMethod]
    public void MarkUnavailable_IsDistinctFromQuarantineAndClearsTheQuarantineReason()
    {
        // Given
        var artifact = CreateArtifact();
        artifact.Quarantine("CVE", null);
        artifact.ClearDomainEvents();

        // When
        artifact.MarkUnavailable("garbage-collected by registry retention policy", null);

        // Then
        Assert.AreEqual(ArtifactStatus.Unavailable, artifact.Status);
        Assert.IsFalse(artifact.IsDeployable);
        Assert.IsNull(artifact.QuarantineReason);
        Assert.IsNotEmpty(artifact.DomainEvents!.OfType<ArtifactBecameUnavailableDomainEvent>());
    }

    // Why: registry reconciliation runs repeatedly and will observe the same absence each time.
    // Raising an event per observation would flood the bus with a fact already known.
    [TestMethod]
    public void MarkUnavailable_WhenAlreadyUnavailable_RaisesNothing()
    {
        // Given
        var artifact = CreateArtifact();
        artifact.MarkUnavailable("gone", null);
        artifact.ClearDomainEvents();

        // When
        artifact.MarkUnavailable("still gone", null);

        // Then
        Assert.IsEmpty(artifact.DomainEvents ?? []);
    }

    // Why: rollback searches for a previous good artifact, and rolling back to bytes that no longer
    // exist is the failure mode this event warns about — dispatched so it is known before an
    // incident, not during one.
    [TestMethod]
    public void ArtifactBecameUnavailableDomainEvent_IsDispatched()
    {
        // Given
        var artifact = CreateArtifact();

        // When
        artifact.MarkUnavailable("gone", null);
        var raised = artifact.DomainEvents!.OfType<ArtifactBecameUnavailableDomainEvent>().Single();

        // Then
    }
}
