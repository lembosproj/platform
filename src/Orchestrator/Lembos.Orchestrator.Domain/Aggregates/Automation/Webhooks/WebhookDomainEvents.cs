using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;

/// <param name="EnvironmentIds">Environments its workflow and instance events are narrowed to; empty for all.</param>
/// <param name="SubjectIds">Components and resources they are narrowed to, as <c>type:id</c>; empty for all.</param>
public record WebhookAddedDomainEvent(
    Guid EntityId,
    Guid GroupId,
    string Name,
    string Url,
    IReadOnlyList<string> EventTypes,
    IReadOnlyList<Guid> EnvironmentIds,
    IReadOnlyList<string> SubjectIds) : IDomainEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => "webhook-added";

    public string Describe() =>
        $"Added to post {Count(EventTypes.Count, "type")} of event to {Url}"
        + (WebhookNarrowing.Of(EnvironmentIds, SubjectIds) is { } narrowed ? $", narrowed to {narrowed}" : string.Empty)
        + "; waiting for it to answer a test event";
}

public record WebhookVerificationRequestedDomainEvent(Guid EntityId, string Url) : IDomainEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => "webhook-verification-requested";

    public string Describe() => $"A test event was asked for, to be sent to {Url}";
}

public record WebhookRenamedDomainEvent(Guid EntityId, string OldName, string NewName) : IDomainEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => "webhook-renamed";

    public string Describe() => $"Renamed from {OldName} to {NewName}";
}

public record WebhookUrlChangedDomainEvent(Guid EntityId, string OldUrl, string NewUrl) : IDomainEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => "webhook-url-changed";

    public string Describe() => $"Now posts to {NewUrl} rather than {OldUrl}; waiting for it to answer a test event";
}

public record WebhookEventTypesChangedDomainEvent(Guid EntityId, IReadOnlyList<string> EventTypes) : IDomainEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => "webhook-event-types-changed";

    public string Describe() => $"Event types changed: {List(EventTypes)}";
}

public record WebhookSubgroupsChangedDomainEvent(Guid EntityId, bool IncludeSubgroups) : IDomainEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => "webhook-subgroups-changed";

    public string Describe() => IncludeSubgroups ? "Now covers what subgroups own" : "No longer covers what subgroups own";
}

/// <param name="EnvironmentIds">
/// The environments its workflow and instance events are narrowed to now; empty for all.
/// </param>
/// <param name="SubjectIds">
/// The components and resources they are narrowed to now, as <c>type:id</c>; empty for all.
/// </param>
public record WebhookNarrowingChangedDomainEvent(
    Guid EntityId,
    IReadOnlyList<Guid> EnvironmentIds,
    IReadOnlyList<string> SubjectIds) : IDomainEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => "webhook-narrowing-changed";

    public string Describe() =>
        WebhookNarrowing.Of(EnvironmentIds, SubjectIds) is { } narrowed
            ? $"Narrowed to {narrowed}"
            : "No longer narrowed: it hears of every environment, component and resource its events are about";
}

public record WebhookPausedDomainEvent(Guid EntityId, bool Paused) : IDomainEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => Paused ? "webhook-paused" : "webhook-resumed";

    public string Describe() => Paused ? "Paused: nothing new is sent to it until it is resumed" : "Resumed";
}

public record WebhookVerifiedDomainEvent(Guid EntityId, string Url) : IDomainEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => "webhook-verified";

    public string Describe() => $"Connected: {Url} accepted its test event";
}

public record WebhookVerificationFailedDomainEvent(Guid EntityId, string Url, string Reason) : IDomainEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => "webhook-verification-failed";

    public string Describe() => Because($"{Url} did not accept its test event", Excerpt(Reason));
}

public record WebhookDeliveredDomainEvent(Guid EntityId, DateTimeOffset At) : IProgressEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => "webhook-delivered";

    public string Describe() => "An event reached its endpoint";
}

public record WebhookRemovedDomainEvent(Guid EntityId, Guid GroupId, string Name, string Url) : IDomainEvent
{
    public string EntityType => AutomationEntityTypes.Webhook;
    public string EventName => "webhook-removed";

    public string Describe() => $"Removed; nothing is posted to {Url} any more";
}

public record WebhookDeliveryOwedDomainEvent(Guid EntityId, Guid WebhookId) : IProgressEvent
{
    public string EntityType => AutomationEntityTypes.WebhookDelivery;
    public string EventName => "webhook-delivery-owed";

    public string Describe() => "An event is owed to a webhook, for the Worker to send";
}

/// <param name="Status">A <c>WebhookDeliveryStatus</c>: <c>Sent</c> or <c>Failed</c>.</param>
public record WebhookDeliveryRecordedDomainEvent(
    Guid EntityId,
    Guid WebhookId,
    string Status,
    int? StatusCode,
    string? Error) : IProgressEvent
{
    public string EntityType => AutomationEntityTypes.WebhookDelivery;
    public string EventName => "webhook-delivery-recorded";

    public string Describe() => Because($"An event's delivery was recorded as {Term(Status)}", Excerpt(Error));
}

/// <summary>A webhook's narrowing as its events say it, by how many of each it names.</summary>
internal static class WebhookNarrowing
{
    /// <summary><c>two environments and one component</c>; null for a webhook narrowed to nothing.</summary>
    public static string? Of(IReadOnlyCollection<Guid> environmentIds, IReadOnlyCollection<string> subjectIds)
    {
        var components = subjectIds.Count(subject => subject.StartsWith(CatalogEntityTypes.Component + ":", StringComparison.Ordinal));
        var resources = subjectIds.Count(subject => subject.StartsWith(CatalogEntityTypes.Resource + ":", StringComparison.Ordinal));

        if (environmentIds.Count + components + resources == 0)
            return null;

        return List(
        [
            environmentIds.Count > 0 ? Count(environmentIds.Count, "environment") : string.Empty,
            components > 0 ? Count(components, "component") : string.Empty,
            resources > 0 ? Count(resources, "resource") : string.Empty
        ]);
    }
}
