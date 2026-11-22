using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;

/// <summary>
/// A specific built thing that can be deployed, as an OCI artifact in a registry: an image, or a zip or a jar pushed as
/// an artifact of its own media type. Its identity is its content digest, and it carries where it came from.
/// </summary>
/// <remarks>
/// Every artifact is an OCI artifact, so it has no type of its own. The platform does not record its media type yet.
/// It is not a <see cref="VersionEntity"/>, because an artifact is itself a version (ADR005).
/// </remarks>
public class Artifact : OwnedEntity<Principal, Group>, IAggregateRoot
{
    public EntityRef ComponentRef { get; private set; } = null!;

    /// <summary>The registry host and repository.</summary>
    public string Repository { get; private set; } = null!;

    /// <summary>
    /// The content digest, such as <c>sha256:…</c>, and the artifact's real identity. A tag can be moved or deleted
    /// upstream, but the digest cannot.
    /// </summary>
    public string Digest { get; private set; } = null!;

    /// <summary>
    /// The tag CI applied, such as <c>1.4.2</c>. It is never used to resolve what to deploy, because tags move.
    /// </summary>
    public string? Tag { get; private set; }

    public ArtifactProvenance Provenance { get; private set; } = null!;

    public ArtifactStatus Status { get; private set; }
    public string? QuarantineReason { get; private set; }

    public DateTimeOffset PublishedAt { get; private set; }

    // EF Core
    protected Artifact() { }

    public Artifact(
        EntityRef componentRef,
        string repository,
        string digest,
        string? tag,
        ArtifactProvenance provenance,
        Guid ownerId,
        Guid? createdById)
        : base(ownerId, createdById)
    {
        if (componentRef is null)
            throw new OrchestratorDomainException("An artifact must reference the component it was built from.");
        if (componentRef.Type != CatalogEntityTypes.Component)
            throw new OrchestratorDomainException(
                $"An artifact's component reference must be a component, not '{componentRef.Type}'.");
        if (string.IsNullOrWhiteSpace(repository))
            throw new OrchestratorDomainException("Artifact repository is required.");
        if (string.IsNullOrWhiteSpace(digest))
            throw new OrchestratorDomainException(
                "Artifact digest is required — it is the artifact's identity, and without it " +
                "nothing can guarantee the bytes promoted to production are the ones that were tested.");

        Id = Guid.CreateVersion7();
        ComponentRef = componentRef;
        Repository = repository.Trim();
        Digest = digest.Trim();
        Tag = string.IsNullOrWhiteSpace(tag) ? null : tag.Trim();
        Provenance = provenance ?? throw new OrchestratorDomainException("Artifact provenance is required.");
        Status = ArtifactStatus.Available;
        PublishedAt = DateTimeOffset.UtcNow;

        RaiseDomainEvent(new ArtifactPublishedDomainEvent(
            Id, componentRef.Id, Repository, Digest, Tag, Provenance.SourceCommit));
    }

    public EntityRef ToRef() => EntityRef.To(InfrastructureEntityTypes.Artifact, Id);

    /// <summary>The full immutable coordinate, which is what an executor pulls.</summary>
    public string Coordinate => $"{Repository}@{Digest}";

    /// <summary>
    /// A quarantined artifact must not be deployed, even to an environment where it already runs, so that it spreads no
    /// further.
    /// </summary>
    public bool IsDeployable => Status == ArtifactStatus.Available;

    // ── Provenance attestations, recorded after publication ──

    /// <summary>
    /// Attaches a signature verification result. Signing usually ends after the image is pushed, so it is recorded
    /// apart from construction.
    /// </summary>
    public void RecordSignature(string signatureRef, Guid? modifiedByUserId)
    {
        if (string.IsNullOrWhiteSpace(signatureRef))
            throw new OrchestratorDomainException("A signature reference is required.");

        Provenance = Provenance.WithSignature(signatureRef);
        Touch(modifiedByUserId);
        RaiseDomainEvent(new ArtifactAttestationRecordedDomainEvent(Id, "signature", signatureRef));
    }

    public void RecordSbom(string sbomRef, Guid? modifiedByUserId)
    {
        if (string.IsNullOrWhiteSpace(sbomRef))
            throw new OrchestratorDomainException("An SBOM reference is required.");

        Provenance = Provenance.WithSbom(sbomRef);
        Touch(modifiedByUserId);
        RaiseDomainEvent(new ArtifactAttestationRecordedDomainEvent(Id, "sbom", sbomRef));
    }

    // ── Lifecycle ──

    /// <summary>
    /// Blocks this artifact from further deployment: a CVE disclosed against it, a leaked credential built in, or a
    /// bad build.
    /// </summary>
    public void Quarantine(string reason, Guid? modifiedByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("A reason is required to quarantine an artifact.");
        if (Status == ArtifactStatus.Quarantined)
            throw new OrchestratorDomainException($"Artifact '{Coordinate}' is already quarantined.");

        Status = ArtifactStatus.Quarantined;
        QuarantineReason = reason;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ArtifactQuarantinedDomainEvent(Id, ComponentRef.Id, Coordinate, reason));
    }

    public void ReleaseFromQuarantine(Guid? modifiedByUserId)
    {
        if (Status != ArtifactStatus.Quarantined)
            throw new OrchestratorDomainException($"Artifact '{Coordinate}' is not quarantined.");

        Status = ArtifactStatus.Available;
        QuarantineReason = null;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ArtifactReleasedFromQuarantineDomainEvent(Id, Coordinate));
    }

    /// <summary>
    /// Records that the artifact can no longer be fetched: the registry deleted it, or its repository was removed. It
    /// is an observation, not a decision like quarantine, so a deletion by a retention policy does not look like a
    /// security finding.
    /// </summary>
    public void MarkUnavailable(string reason, Guid? modifiedByUserId)
    {
        if (Status == ArtifactStatus.Unavailable)
            return;

        Status = ArtifactStatus.Unavailable;
        QuarantineReason = null;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new ArtifactBecameUnavailableDomainEvent(Id, Coordinate, reason));
    }
}
