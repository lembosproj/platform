using Lembos.Core;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

public record InstanceSpecCreatedDomainEvent(
    Guid EntityId,
    string Type,
    Guid SubjectId) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.InstanceSpec;
    public string EventName => "instance-spec-created";

    public string Describe() => $"Created for {Article.Before(Term(Type))}";
}

/// <summary>
/// Dispatched for a resource: publishing a resource's spec version makes its release. A component's release is made
/// from a build, so this event starts no work for a component (see ADR015).
/// </summary>
public record InstanceSpecVersionPublishedDomainEvent(
    Guid EntityId,
    string Type,
    Guid SubjectId,
    Guid InstanceSpecVersionId,
    string VersionTag) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.InstanceSpec;
    public string EventName => "instance-spec-version-published";

    public string Describe() => $"Version {VersionTag} published";
}

public record InstanceSpecVersionStatusChangedDomainEvent(
    Guid EntityId,
    Guid InstanceSpecVersionId,
    string VersionTag,
    string OldStatus,
    string NewStatus,
    string? Reason = null) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.InstanceSpec;
    public string EventName => "instance-spec-version-status-changed";

    public string Describe() => VersionStatusChanged("Version", VersionTag, OldStatus, NewStatus, Reason);
}

/// <summary>
/// A draft's content was revised in place.
/// </summary>
/// <remarks>
/// Not dispatched: nothing may pin a draft, so revising one changes no workload instance. The content hash shows in
/// the trail whether the declaration changed or only the notes did.
/// </remarks>
public record InstanceSpecVersionAmendedDomainEvent(
    Guid EntityId,
    Guid InstanceSpecVersionId,
    string VersionTag,
    string? ContentHash) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.InstanceSpec;
    public string EventName => "instance-spec-version-amended";

    public string Describe() => $"Draft version {VersionTag} revised";
}

/// <summary>
/// A draft was removed, freeing its tag. The row is gone, so this event is the only record of why the tag was free
/// for a later version.
/// </summary>
public record InstanceSpecVersionDiscardedDomainEvent(
    Guid EntityId,
    Guid InstanceSpecVersionId,
    string VersionTag) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.InstanceSpec;
    public string EventName => "instance-spec-version-discarded";

    public string Describe() => $"Draft version {VersionTag} discarded, freeing its tag";
}

/// <summary>A subject's releases stop at the stops the suspension covers (ADR015).</summary>
public record InstanceSpecReleasesSuspendedDomainEvent(
    Guid EntityId,
    Guid SubjectId,
    string Reason) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.InstanceSpec;
    public string EventName => "instance-spec-releases-suspended";

    public string Describe() => Because("Releases suspended", Reason);
}

/// <summary>Dispatched: every release of the subject that was waiting on the suspension goes on.</summary>
public record InstanceSpecReleasesResumedDomainEvent(
    Guid EntityId,
    Guid SubjectId) : IDomainEvent
{
    public string EntityType => DeliveryEntityTypes.InstanceSpec;
    public string EventName => "instance-spec-releases-resumed";

    public string Describe() => "Releases resumed, so the ones waiting go on";
}
