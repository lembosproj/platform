using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Automation;

/// <summary>One event owed to one webhook: sent once, sent again on request under the same id, kept 30 days (ADR020).</summary>
[TestClass]
public class WebhookDeliveryTests
{
    private static readonly Guid Webhook = Guid.CreateVersion7();
    private static readonly DateTimeOffset At = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    private static WebhookDelivery Owed() =>
        new(Webhook, "0199aa", WebhookEventTypes.GroupFailed, """{"specversion":"1.0"}""", "group-execution", Guid.CreateVersion7(), At);

    [TestMethod]
    public void New_IsOwed_ForTheWorkerToSend()
    {
        // When
        var delivery = Owed();

        // Then
        Assert.AreEqual(WebhookDeliveryStatus.Pending, delivery.Status);
        Assert.AreEqual(Webhook, delivery.DomainEvents!.OfType<WebhookDeliveryOwedDomainEvent>().Single().WebhookId);
    }

    // Why: the Worker's activity is retried after it reported, and a late failure must not undo what was delivered.
    [TestMethod]
    public void Record_OnceSent_ChangesNothingMore()
    {
        // Given
        var delivery = Owed();
        delivery.Record(WebhookDeliveryStatus.Sent, 204, null, At.AddSeconds(1));

        // When
        delivery.Record(WebhookDeliveryStatus.Failed, null, "The connection was reset.", At.AddSeconds(2));

        // Then
        Assert.AreEqual(WebhookDeliveryStatus.Sent, delivery.Status);
        Assert.AreEqual(1, delivery.Attempts);
        Assert.AreEqual(204, delivery.LastStatusCode);
        Assert.AreEqual(At.AddSeconds(1), delivery.SentAt);
    }

    [TestMethod]
    public void Record_AFailure_KeepsWhatTheEndpointSaid()
    {
        // Given
        var delivery = Owed();

        // When
        delivery.Record(WebhookDeliveryStatus.Failed, 410, "It answered 410 Gone.", At);

        // Then
        Assert.AreEqual(WebhookDeliveryStatus.Failed, delivery.Status);
        Assert.AreEqual(410, delivery.LastStatusCode);
        Assert.AreEqual("It answered 410 Gone.", delivery.LastError);
        Assert.IsNull(delivery.SentAt);
    }

    [TestMethod]
    public void Record_AsPending_IsRefused() =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() => Owed().Record(WebhookDeliveryStatus.Pending, null, null, At));

    // Why: "Send again" is the same event — its receiver tells it already has it by the id — so the body and id stay.
    [TestMethod]
    public void Redeliver_OwesTheSameEventAgain()
    {
        // Given
        var delivery = Owed();
        delivery.Record(WebhookDeliveryStatus.Failed, 500, "It answered 500 Internal Server Error.", At);
        delivery.ClearDomainEvents();

        // When
        delivery.Redeliver();

        // Then
        Assert.AreEqual(WebhookDeliveryStatus.Pending, delivery.Status);
        Assert.AreEqual("0199aa", delivery.EventId);
        Assert.IsNotNull(delivery.DomainEvents!.OfType<WebhookDeliveryOwedDomainEvent>().SingleOrDefault());
    }

    [TestMethod]
    public void Redeliver_OneStillOnItsWay_RaisesNothing()
    {
        // Given
        var delivery = Owed();
        delivery.ClearDomainEvents();

        // When
        delivery.Redeliver();

        // Then
        Assert.IsNull(delivery.DomainEvents?.FirstOrDefault());
    }

    [TestMethod]
    public void IsPastRetention_OnlyOnceOlderThanTheLogKeeps()
    {
        // Given
        var delivery = Owed();

        // Then
        Assert.IsFalse(delivery.IsPastRetention(At + WebhookDelivery.KeptFor));
        Assert.IsTrue(delivery.IsPastRetention(At + WebhookDelivery.KeptFor + TimeSpan.FromSeconds(1)));
    }
}
