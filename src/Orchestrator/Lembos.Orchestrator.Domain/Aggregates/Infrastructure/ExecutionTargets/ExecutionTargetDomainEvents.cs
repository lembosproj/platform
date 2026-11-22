using Lembos.Core;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

public record ExecutionTargetRegisteredDomainEvent(
    Guid EntityId,
    string Name,
    string Provider,
    string Type,
    string CredentialMethod,
    IReadOnlyList<string> Capabilities) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-registered";

    public string Describe() => Capabilities.Count == 0
            ? $"Registered as {EventWording.Name(Name)}: {Term(Type)} on {Term(Provider)}, by {Term(CredentialMethod)}"
            : $"Registered as {EventWording.Name(Name)}: {Term(Type)} on {Term(Provider)}, by {Term(CredentialMethod)}, "
              + $"with capabilities {List(Capabilities)}";
}

/// <summary>Not dispatched. The next tool step reads the new credential without being told.</summary>
/// <remarks>
/// Recorded because an auditor asks about a change of credential. It carries the method, so a change of <em>how</em>
/// the platform authenticates shows without reading the target. It never carries the secret.
/// </remarks>
public record ExecutionTargetCredentialChangedDomainEvent(
    Guid EntityId,
    string Name,
    string CredentialMethod,
    string CredentialName) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-credential-changed";

    public string Describe() => $"Now authenticates with {CredentialName}, by {Term(CredentialMethod)}";
}

/// <summary>
/// Dispatched: a connection check is due. Raised when the target is registered or generated, when its connection or
/// credential changes, and when somebody asks.
/// </summary>
public record ExecutionTargetCheckRequestedDomainEvent(Guid EntityId, string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-check-requested";

    public string Describe() => "Connection check requested";
}

/// <summary>
/// A connection check ended without an answer, because it could not ask or there was nothing to check. The ask is
/// closed and the last answer stays. A person decides whether to ask again (ADR018).
/// </summary>
public record ExecutionTargetCheckRequestClosedDomainEvent(Guid EntityId, string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-check-request-closed";

    public string Describe() => "Connection check ended unanswered";
}

/// <summary>
/// Raised only when the answer changes, because checks and real work mostly find the same answer. The same rule holds
/// for <c>BlueprintVersionAvailabilityChangedDomainEvent</c>.
/// </summary>
/// <param name="CheckId">
/// The check's group execution, so whatever shows the event can open the check. Null for an answer that no check
/// recorded, such as a directory sync's.
/// </param>
public record ExecutionTargetVerificationChangedDomainEvent(
    Guid EntityId,
    string Name,
    string Status,
    string? Message,
    Guid? CheckId = null) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-verification-changed";

    public string Describe() => Because($"Connection check found it {Term(Status)}", Excerpt(Message));
}

public record ExecutionTargetCapabilitiesChangedDomainEvent(
    Guid EntityId,
    string Name,
    IReadOnlyList<string> OldCapabilities,
    IReadOnlyList<string> NewCapabilities) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-capabilities-changed";

    public string Describe() => Delta("Capabilities", OldCapabilities, NewCapabilities);
}

public record ExecutionTargetDrainingDomainEvent(
    Guid EntityId,
    string Name,
    string? Reason) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-draining";

    public string Describe() => Because("Draining, so work moves off it", Reason);
}

public record ExecutionTargetActivatedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-activated";

    public string Describe() => "Activated, so work may be placed on it";
}

public record ExecutionTargetDecommissionedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-decommissioned";

    public string Describe() => "Decommissioned; anything still placed on it is stranded";
}

/// <summary>Removed with the level that built it. The row is gone, so this last event records where it went.</summary>
public record ExecutionTargetRemovedDomainEvent(
    Guid EntityId,
    string Name,
    Guid? EnvironmentId,
    string? SlotName) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-removed";

    public string Describe() => SlotName is { Length: > 0 } slot
            ? $"Removed with the level that generated it, in slot {slot}"
            : "Removed with the level that generated it";
}

/// <summary>An environment blueprint's level built something work can be deployed into.</summary>
public record ExecutionTargetGeneratedDomainEvent(
    Guid EntityId,
    string Name,
    string Type,
    Guid ParentId,
    Guid EnvironmentId,
    string? SlotName) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-generated";

    public string Describe() => SlotName is { Length: > 0 } slot
            ? $"Generated as {EventWording.Name(Name)}, {Article.Before(Term(Type))}, by its environment's level in slot {slot}"
            : $"Generated as {EventWording.Name(Name)}, {Article.Before(Term(Type))}, by its environment's level";
}

/// <summary>A rebuilt level published where its target now is, and the target followed.</summary>
public record ExecutionTargetGeneratedConnectionChangedDomainEvent(Guid EntityId, string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-generated-connection-changed";

    public string Describe() => "Connection followed its rebuilt level to where it is now";
}

public record ExecutionTargetRenamedDomainEvent(
    Guid EntityId,
    string OldName,
    string NewName) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-renamed";

    public string Describe() => Renamed(OldName, NewName);
}

public record ExecutionTargetDescriptionChangedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-description-changed";

    public string Describe() => "Description changed";
}

/// <summary>The S3 or Cloud Storage bucket for state changed, but not what the target reaches or how.</summary>
public record ExecutionTargetStateBucketChangedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-state-bucket-changed";

    public string Describe() => "State bucket moved: levels keeping their state in a bucket here keep it somewhere else now";
}

public record ExecutionTargetStateStorageChangedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => InfrastructureEntityTypes.ExecutionTarget;
    public string EventName => "execution-target-state-storage-changed";

    public string Describe() => "State storage moved: levels keeping their state in Azure here keep it somewhere else now";
}
