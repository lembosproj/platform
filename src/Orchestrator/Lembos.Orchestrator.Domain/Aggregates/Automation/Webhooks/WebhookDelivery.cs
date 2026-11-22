using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;

/// <summary>Whether a delivery has reached its endpoint.</summary>
public enum WebhookDeliveryStatus
{
    Pending = 1,
    Sent = 2,
    Failed = 3
}

/// <summary>One event owed to one webhook, and how sending it went (ADR020).</summary>
/// <remarks>
/// The body is written once, when the event is owed. A retry or a redelivery sends the same bytes under the same id, so
/// a receiver that took it once can tell that it has it.
/// </remarks>
public class WebhookDelivery : Entity, IAggregateRoot
{
    public const int EventIdMaxLength = 64;
    public const int EventTypeMaxLength = 128;
    public const int SubjectTypeMaxLength = 64;
    public const int ErrorMaxLength = 1000;

    /// <summary>How long a delivery is kept, from when it was owed.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromDays(30);

    public Guid WebhookId { get; private set; }

    /// <summary>
    /// The event's id, as its CloudEvents <c>id</c> and <c>webhook-id</c>, shared by every webhook it went to.
    /// </summary>
    public string EventId { get; private set; } = null!;

    public string EventType { get; private set; } = null!;

    /// <summary>The CloudEvent, as JSON, exactly as it is sent.</summary>
    public string Body { get; private set; } = null!;

    /// <summary>
    /// The entity type of what the event is about: <c>group-execution</c>, <c>workload-instance</c>, a checked
    /// entity's type.
    /// </summary>
    public string SubjectType { get; private set; } = null!;

    public Guid SubjectId { get; private set; }

    public WebhookDeliveryStatus Status { get; private set; }

    /// <summary>How many times an outcome was recorded for it.</summary>
    public int Attempts { get; private set; }

    /// <summary>The HTTP status the endpoint last answered with; null where it never answered.</summary>
    public int? LastStatusCode { get; private set; }

    public string? LastError { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }

    // EF Core
    protected WebhookDelivery() { }

    public WebhookDelivery(
        Guid webhookId,
        string eventId,
        string eventType,
        string body,
        string subjectType,
        Guid subjectId,
        DateTimeOffset at)
    {
        if (webhookId == Guid.Empty || subjectId == Guid.Empty)
            throw new OrchestratorDomainException("A delivery names its webhook and what its event is about.");
        if (string.IsNullOrWhiteSpace(eventId) || eventId.Length > EventIdMaxLength)
            throw new OrchestratorDomainException($"An event's id is 1 to {EventIdMaxLength} characters.");
        if (string.IsNullOrWhiteSpace(eventType) || string.IsNullOrWhiteSpace(body) || string.IsNullOrWhiteSpace(subjectType))
            throw new OrchestratorDomainException("A delivery carries its event's type, its body and what it is about.");

        Id = Guid.CreateVersion7();
        WebhookId = webhookId;
        EventId = eventId;
        EventType = eventType;
        Body = body;
        SubjectType = subjectType;
        SubjectId = subjectId;
        Status = WebhookDeliveryStatus.Pending;
        CreatedAt = at;

        RaiseDomainEvent(new WebhookDeliveryOwedDomainEvent(Id, webhookId));
    }

    /// <summary>What sending it came to. Once sent, it stays sent: a retried report changes nothing.</summary>
    /// <param name="error">Why it failed, in words a person can act on.</param>
    public void Record(WebhookDeliveryStatus outcome, int? statusCode, string? error, DateTimeOffset at)
    {
        if (outcome == WebhookDeliveryStatus.Pending)
            throw new OrchestratorDomainException("A delivery is recorded as sent or failed.");
        if (Status == WebhookDeliveryStatus.Sent)
            return;

        Attempts++;
        Status = outcome;
        LastStatusCode = statusCode;
        SentAt = outcome == WebhookDeliveryStatus.Sent ? at : null;
        LastError = outcome == WebhookDeliveryStatus.Sent ? null : Truncate(error);

        RaiseDomainEvent(new WebhookDeliveryRecordedDomainEvent(Id, WebhookId, outcome.ToString(), statusCode, LastError));
    }

    public void Redeliver()
    {
        if (Status == WebhookDeliveryStatus.Pending)
            return;

        Status = WebhookDeliveryStatus.Pending;
        SentAt = null;

        RaiseDomainEvent(new WebhookDeliveryOwedDomainEvent(Id, WebhookId));
    }

    /// <summary>Whether it is older than the log keeps, at <paramref name="now"/>.</summary>
    public bool IsPastRetention(DateTimeOffset now) => CreatedAt < Retention.Cutoff(KeptFor, now);

    private static string? Truncate(string? error) =>
        error is null ? null : error.Length <= ErrorMaxLength ? error : error[..(ErrorMaxLength - 1)] + "…";
}
