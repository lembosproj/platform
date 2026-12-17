using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;

public record DocumentationSourceChangedDomainEvent(
    Guid EntityId,
    string SubjectType,
    Guid SubjectId,
    string? OldSource,
    string? NewSource) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Documentation;
    public string EventName => "documentation-source-changed";

    public string Describe() => (OldSource, NewSource) switch
    {
        (_, null) => $"Removed the documentation source of the {Term(SubjectType)}; it was {OldSource}",
        (null, _) => $"Set the documentation source of the {Term(SubjectType)} to {NewSource}",
        _ => $"Changed the documentation source of the {Term(SubjectType)} from {OldSource} to {NewSource}"
    };
}

/// <summary>A read was asked for: by a person, by a changed source, or by an ask a read left open.</summary>
/// <remarks>Progress, not an audit entry: the change or the person that asked is already recorded.</remarks>
public record DocumentationReadRequestedDomainEvent(
    Guid EntityId,
    string SubjectType,
    Guid SubjectId,
    string Source) : IProgressEvent
{
    public string EntityType => CatalogEntityTypes.Documentation;
    public string EventName => "documentation-read-requested";

    public string Describe() => $"Asked to read the documentation of the {Term(SubjectType)} from {Source}";
}

public record DocumentationReadStartedDomainEvent(
    Guid EntityId,
    string SubjectType,
    Guid SubjectId,
    Guid ReadId) : IProgressEvent
{
    public string EntityType => CatalogEntityTypes.Documentation;
    public string EventName => "documentation-read-started";

    public string Describe() => $"Started reading the documentation of the {Term(SubjectType)}";
}

public record DocumentationReadDomainEvent(
    Guid EntityId,
    string SubjectType,
    Guid SubjectId,
    string Commit,
    int Pages,
    string Source) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Documentation;
    public string EventName => "documentation-read";

    public string Describe() =>
        $"Read {Count(Pages, "page")} of the {Term(SubjectType)}'s documentation from {Source}, at commit {Short(Commit)}";

    private static string Short(string commit) => commit.Length > 12 ? commit[..12] : commit;
}

public record DocumentationReadFailedDomainEvent(
    Guid EntityId,
    string SubjectType,
    Guid SubjectId,
    string Message,
    string Source) : IDomainEvent
{
    public string EntityType => CatalogEntityTypes.Documentation;
    public string EventName => "documentation-read-failed";

    public string Describe() =>
        Because($"Could not read the {Term(SubjectType)}'s documentation from {Source}", Excerpt(Message));
}
