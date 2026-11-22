using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

/// <summary>Whether a delivery has gone out.</summary>
public enum DeliveryStatus
{
    Pending = 1,
    Sent = 2,
    Failed = 3,

    /// <summary>Nothing was sent, on purpose: its recipient's account is no longer active.</summary>
    Skipped = 4
}

/// <summary>
/// One notification owed to one destination, and how sending it went. The delivery writes it, and the Worker sends it
/// (ADR019).
/// </summary>
/// <remarks>
/// What it says is kept with it, not read again from the inbox: a group's destination has no inbox entry, and what was
/// owed is what was true when it was raised.
/// </remarks>
public class NotificationDelivery : Entity, IAggregateRoot
{
    public const int ErrorMaxLength = 1000;

    /// <summary>
    /// The longest that a post's place and its id there may be, for a delivery and for a destination's code alike.
    /// Teams' conversation ids are longer than a hundred characters.
    /// </summary>
    public const int PostedMaxLength = 256;

    public Guid DestinationId { get; private set; }

    /// <summary>The audit entry it tells of. There is one delivery per destination per entry.</summary>
    public Guid AuditEntryId { get; private set; }

    /// <summary>
    /// The recipient's inbox entry, for a person's own destination. The message links to its details.
    /// </summary>
    public Guid? NotificationId { get; private set; }

    public NotificationTopic Topic { get; private set; }

    public string Title { get; private set; } = null!;

    public string Summary { get; private set; } = null!;

    /// <summary>Where it opens, for a group's destination, which has no inbox entry to link to.</summary>
    public NotificationPage Opens { get; private set; } = null!;

    public DeliveryStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? SentAt { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>
    /// The question it tells of, as the inbox names it (<c>group-execution/&lt;id&gt;/approval</c>), so its answer
    /// finds it.
    /// </summary>
    public string? Scope { get; private set; }

    /// <summary>Where it was posted, for a channel whose messages can be edited: a Slack or Teams chat.</summary>
    public string? PostedIn { get; private set; }

    /// <summary>Its message's id there: Slack's timestamp, Teams' activity id.</summary>
    public string? PostedAs { get; private set; }

    /// <summary>How its question was answered (<c>Approved</c>, <c>Recovered</c>), once it was.</summary>
    public string? Settlement { get; private set; }

    public DateTimeOffset? SettledAt { get; private set; }

    // EF Core
    protected NotificationDelivery() { }

    public NotificationDelivery(
        Guid destinationId,
        Guid auditEntryId,
        Guid? notificationId,
        NotificationTopic topic,
        string title,
        string summary,
        NotificationPage opens,
        DateTimeOffset at,
        string? scope = null)
    {
        if (destinationId == Guid.Empty || auditEntryId == Guid.Empty)
            throw new OrchestratorDomainException("A delivery names its destination and what it tells of.");
        if (string.IsNullOrWhiteSpace(title))
            throw new OrchestratorDomainException("A delivery needs a title.");

        Id = Guid.CreateVersion7();
        DestinationId = destinationId;
        AuditEntryId = auditEntryId;
        NotificationId = notificationId;
        Topic = topic;
        Title = NotificationText.Title(title);
        Summary = NotificationText.Summary(summary);
        Opens = opens with { };
        Scope = scope;
        Status = DeliveryStatus.Pending;
        CreatedAt = at;

        RaiseDomainEvent(new NotificationDeliveryOwedDomainEvent(Id, destinationId));
    }

    /// <summary>
    /// Records the outcome of sending it. Once sent or skipped, it stays so: a retried activity that reports again
    /// changes nothing.
    /// </summary>
    /// <param name="reason">Why it failed, or why it was skipped.</param>
    /// <param name="postedIn">Where a channel that edits its messages posted it.</param>
    /// <param name="postedAs">That message's id there.</param>
    public void Record(
        DeliveryStatus outcome,
        string? reason,
        DateTimeOffset at,
        string? postedIn = null,
        string? postedAs = null)
    {
        if (outcome == DeliveryStatus.Pending)
            throw new OrchestratorDomainException("A delivery is recorded as sent, failed or skipped.");
        if (Status is DeliveryStatus.Sent or DeliveryStatus.Skipped)
            return;

        Attempts++;
        Status = outcome;
        SentAt = outcome == DeliveryStatus.Sent ? at : null;
        LastError = outcome == DeliveryStatus.Sent || reason is null ? null : NotificationText.Cut(reason, ErrorMaxLength);

        if (outcome == DeliveryStatus.Sent)
        {
            PostedIn = postedIn;
            PostedAs = postedAs;
        }

        RaiseDomainEvent(new NotificationDeliveryRecordedDomainEvent(Id, DestinationId, outcome.ToString(), LastError));
    }

    /// <summary>
    /// Records how its question was answered, so a post that can be edited says so rather than still asking.
    /// </summary>
    /// <remarks>
    /// Kept whether or not it has gone out, so one sent after the answer goes out answered. Only one already posted
    /// needs an edit. The first answer is kept, as in the inbox: the approver's own "You approved" is not overwritten
    /// by the "Approved" that follows, and a second answer to the same question edits nothing.
    /// </remarks>
    public void Settle(string settlement, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(settlement) || Settlement is not null)
            return;

        Settlement = NotificationText.Settlement(settlement);
        SettledAt = at;

        if (Status == DeliveryStatus.Sent && PostedAs is not null)
            RaiseDomainEvent(new NotificationDeliverySettledDomainEvent(Id, DestinationId));
    }
}
