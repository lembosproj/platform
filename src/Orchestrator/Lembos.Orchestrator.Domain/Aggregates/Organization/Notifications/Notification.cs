using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

/// <summary>
/// One entry in a person's inbox about something they were told: a plan that waits for their approval, a promotion
/// that failed, a check that stopped passing (ADR019).
/// </summary>
public class Notification : Entity, IAggregateRoot
{
    public const int ScopeMaxLength = 256;
    public const int TitleMaxLength = 256;
    public const int SummaryMaxLength = 512;
    public const int SettlementMaxLength = 256;

    public Guid RecipientId { get; private set; }

    public NotificationTopic Topic { get; private set; }

    /// <summary>
    /// What it is about, as a path: <c>group-execution/&lt;id&gt;/approval </c>,
    /// <c>credential/&lt;id&gt;/source-access/Git </c>.
    /// </summary>
    /// <remarks>A path, so abandoning a release settles every scope under <c>release/&lt;id&gt;/</c> at once.</remarks>
    public string Scope { get; private set; } = null!;

    public string Title { get; private set; } = null!;

    /// <summary>The event's own sentence, as the audit trail words it.</summary>
    public string Summary { get; private set; } = null!;

    public NotificationPage Opens { get; private set; } = null!;

    /// <summary>The audit entry it last reflects, so delivering one twice changes nothing.</summary>
    public Guid AuditEntryId { get; private set; }

    public DateTimeOffset RaisedAt { get; private set; }

    public DateTimeOffset? ReadAt { get; private set; }

    public DateTimeOffset? SettledAt { get; private set; }

    /// <summary>How it ended: <c>Approved</c>, <c>Rejected: …</c>, <c>Recovered</c>.</summary>
    public string? Settlement { get; private set; }

    public bool IsRead => ReadAt is not null;

    public bool IsSettled => SettledAt is not null;

    // EF Core
    protected Notification() { }

    private Notification(
        Guid recipientId,
        NotificationTopic topic,
        string scope,
        string title,
        string summary,
        NotificationPage opens,
        Guid auditEntryId,
        DateTimeOffset raisedAt)
    {
        if (recipientId == Guid.Empty)
            throw new OrchestratorDomainException("A notification needs somebody to tell.");
        if (!Enum.IsDefined(topic))
            throw new OrchestratorDomainException($"'{topic}' is not a notification topic.");
        if (string.IsNullOrWhiteSpace(scope) || scope.Length > ScopeMaxLength)
            throw new OrchestratorDomainException($"A notification's scope is 1 to {ScopeMaxLength} characters.");

        Id = Guid.CreateVersion7();
        RecipientId = recipientId;
        Topic = topic;
        Scope = scope;
        Apply(title, summary, opens, auditEntryId, raisedAt);
    }

    public static Notification Raise(
        Guid recipientId,
        NotificationTopic topic,
        string scope,
        string title,
        string summary,
        NotificationPage opens,
        Guid auditEntryId,
        DateTimeOffset raisedAt) =>
        new(recipientId, topic, scope, title, summary, opens, auditEntryId, raisedAt);

    /// <summary>
    /// The same question asked again, such as a check that fails after it recovered, or fails differently. The entry
    /// then says what is true now, and is unread and open again.
    /// </summary>
    public void Reraise(string title, string summary, NotificationPage opens, Guid auditEntryId, DateTimeOffset raisedAt)
    {
        if (auditEntryId == AuditEntryId)
            return;

        Apply(title, summary, opens, auditEntryId, raisedAt);
        ReadAt = null;
        SettledAt = null;
        Settlement = null;
    }

    /// <summary>
    /// Answered elsewhere: approved, rejected or recovered. It also counts as read, because nothing is left for its
    /// recipient to do.
    /// </summary>
    public void Settle(string settlement, Guid auditEntryId, DateTimeOffset settledAt)
    {
        if (IsSettled || auditEntryId == AuditEntryId)
            return;
        if (string.IsNullOrWhiteSpace(settlement))
            throw new OrchestratorDomainException("Settling a notification says how it ended.");

        Settlement = NotificationText.Settlement(settlement);
        SettledAt = settledAt;
        ReadAt ??= settledAt;
        AuditEntryId = auditEntryId;
        Changed();
    }

    public void MarkRead(DateTimeOffset at)
    {
        if (IsRead)
            return;

        ReadAt = at;
        Changed();
    }

    /// <summary>Marks it unread, to keep it for later, whether or not it is settled.</summary>
    public void MarkUnread()
    {
        if (!IsRead)
            return;

        ReadAt = null;
        Changed();
    }

    private void Apply(string title, string summary, NotificationPage opens, Guid auditEntryId, DateTimeOffset raisedAt)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new OrchestratorDomainException("A notification needs a title.");
        if (auditEntryId == Guid.Empty)
            throw new OrchestratorDomainException("A notification reflects an audit entry.");

        Title = NotificationText.Title(title);
        Summary = NotificationText.Summary(summary);
        // A copy of its own: the same page is passed in for everybody a notification is put to, and an entry holding
        // another entry's instance would lose it when that one is written.
        Opens = (opens ?? throw new OrchestratorDomainException("A notification says where it opens.")) with { };
        AuditEntryId = auditEntryId;
        RaisedAt = raisedAt;
        Changed();
    }

    private void Changed() => RaiseDomainEvent(new InboxChangedDomainEvent(Id, RecipientId));
}
