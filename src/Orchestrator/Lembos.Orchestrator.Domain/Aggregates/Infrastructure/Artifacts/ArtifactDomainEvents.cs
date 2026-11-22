using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;

public record ArtifactPublishedDomainEvent(
    Guid EntityId,
    Guid ComponentId,
    string Repository,
    string Digest,
    string? Tag,
    string SourceCommit) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Artifact;
    public string EventName => "artifact-published";

    public string Describe() => $"Published from commit {SourceCommit[..Math.Min(12, SourceCommit.Length)]}";

    string? IDomainEvent.EntityName => Tag is { Length: > 0 } ? $"{Repository}:{Tag}" : Repository;
}

public record ArtifactAttestationRecordedDomainEvent(
    Guid EntityId,
    string AttestationType,
    string Reference) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Artifact;
    public string EventName => "artifact-attestation-recorded";

    public string Describe() => $"Attestation recorded: {Term(AttestationType)}";
}

/// <summary>Anything that runs a quarantined artifact now may need replacing.</summary>
public record ArtifactQuarantinedDomainEvent(
    Guid EntityId,
    Guid ComponentId,
    string Coordinate,
    string Reason) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Artifact;
    public string EventName => "artifact-quarantined";

    public string Describe() => Because("Quarantined", Reason);

    string? IDomainEvent.EntityName => Coordinate;
}

public record ArtifactReleasedFromQuarantineDomainEvent(
    Guid EntityId,
    string Coordinate) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Artifact;
    public string EventName => "artifact-released-from-quarantine";

    public string Describe() => "Released from quarantine, so it may ship again";

    string? IDomainEvent.EntityName => Coordinate;
}

/// <summary>
/// An artifact gone upstream breaks every instance pinned to it. This event warns before a rollback to bytes that no
/// longer exist fails during an incident.
/// </summary>
public record ArtifactBecameUnavailableDomainEvent(
    Guid EntityId,
    string Coordinate,
    string Reason) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.Artifact;
    public string EventName => "artifact-became-unavailable";

    public string Describe() => Because("No longer available where it was published", Reason);

    string? IDomainEvent.EntityName => Coordinate;
}
