using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Organization;

/// <summary>
/// One person's inbox entry: raised unread, settled by an answer elsewhere, raised again when its question comes back
/// (ADR019).
/// </summary>
[TestClass]
public class NotificationTests
{
    private static readonly Guid Recipient = Guid.CreateVersion7();
    private static readonly DateTimeOffset At = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly NotificationPage Opens = new("credential", Guid.CreateVersion7(), "platform/github");

    private static Notification Raised(Guid? auditEntryId = null) =>
        Notification.Raise(
            Recipient, NotificationTopic.CheckFailed, "credential/x/verification", "platform/github fails its check",
            "Now unauthorized", Opens, auditEntryId ?? Guid.CreateVersion7(), At);

    [TestMethod]
    public void Raise_IsUnreadAndOpen_AndTellsTheRecipientsPages()
    {
        // When
        var notification = Raised();

        // Then
        Assert.IsFalse(notification.IsRead);
        Assert.IsFalse(notification.IsSettled);
        Assert.AreEqual(Recipient, notification.DomainEvents!.OfType<InboxChangedDomainEvent>().Single().RecipientId);
    }

    // Why: what a notification says is kept in columns of a fixed length, for the inbox entry and each delivery alike; a
    // longer one fails the commit owing it. Cut, it says there was more, and the page it opens says the rest.
    [TestMethod]
    public void ALongTitleAndSummary_AreCutToWhatIsKept_InTheInboxAndEachDelivery()
    {
        // Given
        var title = new string('t', Notification.TitleMaxLength + 40);
        var summary = new string('s', Notification.SummaryMaxLength * 3);

        // When
        var notification = Notification.Raise(
            Recipient, NotificationTopic.InstanceWorkFailed, "run/x/failed", title, summary, Opens, Guid.CreateVersion7(), At);
        var delivery = new NotificationDelivery(
            Guid.CreateVersion7(), Guid.CreateVersion7(), notification.Id, NotificationTopic.InstanceWorkFailed, title, summary,
            Opens, At);

        // Then
        foreach (var (kept, length) in new[]
                 {
                     (notification.Title, Notification.TitleMaxLength), (notification.Summary, Notification.SummaryMaxLength),
                     (delivery.Title, Notification.TitleMaxLength), (delivery.Summary, Notification.SummaryMaxLength)
                 })
        {
            Assert.AreEqual(length, kept.Length);
            Assert.EndsWith("…", kept);
        }
    }

    [TestMethod]
    public void ATitleAndSummaryThatFit_AreKeptWhole()
    {
        // When
        var delivery = new NotificationDelivery(
            Guid.CreateVersion7(), Guid.CreateVersion7(), null, NotificationTopic.CheckFailed, " Check failed ", "Now unauthorized",
            Opens, At);

        // Then
        Assert.AreEqual("Check failed", delivery.Title);
        Assert.AreEqual("Now unauthorized", delivery.Summary);
    }

    [TestMethod]
    public void Raise_WithoutSomebodyToTell_IsRefused()
    {
        var raise = () => Notification.Raise(
            Guid.Empty, NotificationTopic.InstanceWorkFailed, "run/x/failed", "Run failed", "", Opens, Guid.CreateVersion7(), At);

        Assert.ThrowsExactly<OrchestratorDomainException>(raise);
    }

    // Why: an answer elsewhere leaves its recipient nothing to do, so it must stop counting on their bell — and say
    // how it ended, since they may never have opened it.
    [TestMethod]
    public void Settle_SaysHowItEnded_AndCountsAsRead()
    {
        // Given
        var notification = Raised();

        // When
        notification.Settle("Recovered", Guid.CreateVersion7(), At.AddMinutes(5));

        // Then
        Assert.AreEqual("Recovered", notification.Settlement);
        Assert.IsTrue(notification.IsRead);
        Assert.AreEqual(At.AddMinutes(5), notification.SettledAt);
    }

    // Why: a delivery retried after its commit must change nothing — the audit entry it reflects is the token.
    [TestMethod]
    public void TheSameAuditEntryTwice_ChangesNothing()
    {
        // Given
        var entry = Guid.CreateVersion7();
        var notification = Raised();
        notification.Settle("Recovered", entry, At);
        notification.ClearDomainEvents();

        // When
        notification.Reraise("again", "again", Opens, entry, At.AddMinutes(1));
        notification.Settle("Other", entry, At.AddMinutes(1));

        // Then
        Assert.AreEqual("Recovered", notification.Settlement);
        Assert.IsNull(notification.DomainEvents?.FirstOrDefault());
    }

    // Why: a check that fails again after recovering is news again; an entry left read and settled would bury it.
    [TestMethod]
    public void Reraise_AfterASettlement_IsUnreadAndOpenAgain_AndSaysWhatIsTrueNow()
    {
        // Given
        var notification = Raised();
        notification.Settle("Recovered", Guid.CreateVersion7(), At);

        // When
        notification.Reraise("platform/github fails its check", "Now unreachable", Opens, Guid.CreateVersion7(), At.AddHours(1));

        // Then
        Assert.IsFalse(notification.IsRead);
        Assert.IsFalse(notification.IsSettled);
        Assert.IsNull(notification.Settlement);
        Assert.AreEqual("Now unreachable", notification.Summary);
        Assert.AreEqual(At.AddHours(1), notification.RaisedAt);
    }

    [TestMethod]
    public void MarkRead_ThenUnread_RoundTrips_AndAlreadyReadIsANoOp()
    {
        // Given
        var notification = Raised();
        notification.MarkRead(At);
        notification.ClearDomainEvents();

        // When
        notification.MarkRead(At.AddMinutes(1));

        // Then
        Assert.AreEqual(At, notification.ReadAt);
        Assert.IsNull(notification.DomainEvents?.FirstOrDefault());

        notification.MarkUnread();
        Assert.IsFalse(notification.IsRead);
    }
}
