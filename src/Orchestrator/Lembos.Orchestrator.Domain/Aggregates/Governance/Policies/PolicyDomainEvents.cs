using Lembos.Core;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

public record PolicyCreatedDomainEvent(
    Guid EntityId,
    string Name,
    string Category) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-created";

    public string Describe() => $"Created as {EventWording.Name(Name)}, {Article.Before(Term(Category))} policy";
}

public record PolicyRenamedDomainEvent(
    Guid EntityId,
    string OldName,
    string NewName) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-renamed";

    public string Describe() => Renamed(OldName, NewName);
}

public record PolicyCategoryChangedDomainEvent(
    Guid EntityId,
    string OldCategory,
    string NewCategory) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-category-changed";

    public string Describe() => Changed("Category", Term(OldCategory), Term(NewCategory));
}

public record PolicyScopeChangedDomainEvent(Guid EntityId) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-scope-changed";

    public string Describe() => "Changed which entities it applies to";
}

/// <summary>
/// Carries the enforcement mode, the phase and the rendered rules, so the trail shows the guardrail itself rather than
/// a pointer to it.
/// </summary>
public record PolicyVersionPublishedDomainEvent(
    Guid EntityId,
    Guid PolicyVersionId,
    string VersionTag,
    string Enforcement,
    string EvaluationPhase,
    IReadOnlyList<string> Rules) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-version-published";

    public string Describe()
    {
        var enforced = Enforcement switch
        {
            "Enforce" => "enforced",
            "Warn" => "warning only",
            "Audit" => "recorded only",
            _ => Term(Enforcement)
        };

        return $"Version {VersionTag} published with {Count(Rules.Count, "rule")}, {enforced}, "
               + $"evaluated at {Term(EvaluationPhase)}";
    }
}

/// <summary>
/// A draft version was changed in place: a section saved, or its tag corrected. The content hash shows whether what it
/// decides changed or only its notes did.
/// </summary>
public record PolicyVersionAmendedDomainEvent(
    Guid EntityId,
    Guid PolicyVersionId,
    string VersionTag,
    string? ContentHash) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-version-amended";

    public string Describe() => $"Draft version {VersionTag} revised";
}

/// <summary>A draft version was removed outright, freeing its tag.</summary>
/// <remarks>
/// The row is gone, so this event is the only record. Without it the trail would show a tag appear, disappear, and
/// later reappear on a different version.
/// </remarks>
public record PolicyVersionDiscardedDomainEvent(
    Guid EntityId,
    Guid PolicyVersionId,
    string VersionTag) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-version-discarded";

    public string Describe() => $"Draft version {VersionTag} discarded, freeing its tag";
}

public record PolicyVersionStatusChangedDomainEvent(
    Guid EntityId,
    Guid PolicyVersionId,
    string VersionTag,
    string OldStatus,
    string NewStatus,
    string? Reason = null) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-version-status-changed";

    public string Describe() => VersionStatusChanged("Version", VersionTag, OldStatus, NewStatus, Reason);
}


// Suspending or archiving a guardrail changes what is allowed right now, so anything already in flight
// under it needs re-deciding. That is the one Governance event with a consequence beyond the record.
public record PolicySuspendedDomainEvent(
    Guid EntityId,
    string Name,
    string Reason) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-suspended";

    public string Describe() => Because("Suspended, so its rules are not evaluated", Reason);
}

public record PolicyResumedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-resumed";

    public string Describe() => "Resumed, so its rules are evaluated again";
}

public record PolicyArchivedDomainEvent(
    Guid EntityId,
    string Name,
    string Reason) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-archived";

    public string Describe() => Because("Archived", Reason);
}

public record PolicyRestoredDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-restored";

    public string Describe() => "Restored from the archive";
}

public record PolicyDescriptionChangedDomainEvent(
    Guid EntityId,
    string Name) : IDomainEvent
{
    public string EntityType => GovernanceEntityTypes.Policy;
    public string EventName => "policy-description-changed";

    public string Describe() => "Description changed";
}
