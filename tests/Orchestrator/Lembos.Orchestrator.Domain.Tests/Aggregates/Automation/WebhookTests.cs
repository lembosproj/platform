using Lembos.Orchestrator.Domain.Aggregates.Automation.Webhooks;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Automation;

/// <summary>
/// A group's webhook: nothing is sent until its endpoint accepts the test event, and a new URL is tested again (ADR020).
/// </summary>
[TestClass]
public class WebhookTests
{
    private static readonly Guid Group = Guid.CreateVersion7();
    private static readonly Guid Person = Guid.CreateVersion7();
    private static readonly Guid SigningKey = Guid.CreateVersion7();
    private static readonly DateTimeOffset At = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);
    private const string Url = "https://hooks.example.test/lembos";

    private static readonly Guid Production = Guid.CreateVersion7();
    private static readonly Guid Staging = Guid.CreateVersion7();
    private static readonly EntityRef Payments = EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());
    private static readonly EntityRef Ledger = EntityRef.To(CatalogEntityTypes.Component, Guid.CreateVersion7());
    private static readonly EntityRef Queue = EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7());

    private static Webhook NewWebhook(params string[] eventTypes) =>
        new(Group, "deploy-bot", Url, SigningKey,
            eventTypes.Length > 0 ? eventTypes : [WebhookEventTypes.GroupFailed], includeSubgroups: true,
            environmentIds: null, subjectIds: null, createdById: Person);

    /// <summary>One connected, sent run failures, workflow groups failing or cancelled and checks failing, narrowed as given.</summary>
    private static Webhook Narrowed(IEnumerable<Guid>? environments = null, IEnumerable<EntityRef>? subjects = null)
    {
        var webhook = new Webhook(
            Group, "deploy-bot", Url, SigningKey,
            [WebhookEventTypes.GroupFailed, WebhookEventTypes.GroupCancelled, WebhookEventTypes.CheckFailed],
            includeSubgroups: true, environments, subjects, Person);
        webhook.ConnectByAnswer(webhook.Url, At);
        webhook.ClearDomainEvents();
        return webhook;
    }

    private static Webhook Connected()
    {
        var webhook = NewWebhook();
        webhook.ConnectByAnswer(webhook.Url, At);
        webhook.ClearDomainEvents();
        return webhook;
    }

    // Why: an endpoint is somebody else's until it answers; sending a team's events to an address nobody checked could
    // hand them to a stranger, and a mistyped one would swallow them without a word.
    [TestMethod]
    public void New_WaitsForItsEndpoint_AndAsksForATestEvent()
    {
        // When
        var webhook = NewWebhook();

        // Then
        Assert.AreEqual(WebhookConnection.Pending, webhook.Connection);
        Assert.IsFalse(webhook.Wants(WebhookEventTypes.GroupFailed, null, []));
        Assert.AreEqual(Url, webhook.DomainEvents!.OfType<WebhookVerificationRequestedDomainEvent>().Single().Url);
        Assert.AreEqual(Group, webhook.DomainEvents!.OfType<WebhookAddedDomainEvent>().Single().GroupId);
    }

    [TestMethod]
    public void New_KeepsItsEventTypesInTheCatalogsOrder_OnceEach()
    {
        // When
        var webhook = NewWebhook(WebhookEventTypes.CheckFailed, WebhookEventTypes.GroupStarted, WebhookEventTypes.CheckFailed);

        // Then
        Assert.AreSequenceEqual([WebhookEventTypes.GroupStarted, WebhookEventTypes.CheckFailed], [.. webhook.EventTypes]);
    }

    [TestMethod]
    public void New_WithATypeTheCatalogDoesNotPublish_IsRefused() =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() => NewWebhook("dev.lembos.workflow.group.exploded"));

    // Why: every webhook is sent the test event; subscribing to it would make it look like a choice.
    [TestMethod]
    public void New_SubscribingToTheTestEvent_IsRefused() =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() => NewWebhook(WebhookEventTypes.Verification));

    [TestMethod]
    public void New_WithNoEventTypes_IsRefused() =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            new Webhook(Group, "deploy-bot", Url, SigningKey, [], includeSubgroups: true, null, null, Person));

    [TestMethod]
    [DataRow("http://hooks.example.test/lembos")]
    [DataRow("https://user:secret@hooks.example.test/lembos")]
    [DataRow("ftp://hooks.example.test/lembos")]
    [DataRow("hooks.example.test/lembos")]
    public void NormalizeUrl_RefusesWhatAWebhookMayNotPostTo(string url) =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() => Webhook.NormalizeUrl(url));

    // Why: a developer's receiver on their own machine has no certificate, and refusing it would make webhooks
    // untestable before anything is deployed.
    [TestMethod]
    [DataRow("http://localhost:5005/hooks")]
    [DataRow("http://receiver.localhost/hooks")]
    public void NormalizeUrl_TakesPlainHttpToTheDevelopersOwnMachine(string url) =>
        Assert.AreEqual(url, Webhook.NormalizeUrl($"  {url} "));

    [TestMethod]
    public void ConnectByAnswer_Connects_AndClearsAnEarlierFailure()
    {
        // Given
        var webhook = NewWebhook();
        webhook.RecordVerificationFailure(Url, "It answered 404 Not Found.");

        // When
        webhook.ConnectByAnswer(Url, At);

        // Then
        Assert.IsTrue(webhook.Wants(WebhookEventTypes.GroupFailed, null, []));
        Assert.AreEqual(At, webhook.ConnectedAt);
        Assert.IsNull(webhook.ConnectionMessage);
        Assert.IsNotNull(webhook.DomainEvents!.OfType<WebhookVerifiedDomainEvent>().SingleOrDefault());
    }

    // Why: the URL changed while the test was on its way; an answer from the old address says nothing about the new one.
    [TestMethod]
    public void ConnectByAnswer_FromAnAddressItNoLongerPostsTo_IsDropped()
    {
        // Given
        var webhook = NewWebhook();
        webhook.Update("deploy-bot", "https://other.example.test/hooks", [WebhookEventTypes.GroupFailed], true, [], [], Person);

        // When
        webhook.ConnectByAnswer(Url, At);

        // Then
        Assert.AreEqual(WebhookConnection.Pending, webhook.Connection);
    }

    // Why: the Worker's activity is retried after it reported, and a second report must change nothing.
    [TestMethod]
    public void ConnectByAnswer_WhenConnectedAlready_RaisesNothing()
    {
        // Given
        var webhook = Connected();
        var version = webhook.ConcurrencyToken;

        // When
        webhook.ConnectByAnswer(webhook.Url, At.AddMinutes(5));

        // Then
        Assert.IsNull(webhook.DomainEvents?.FirstOrDefault());
        Assert.AreEqual(At, webhook.ConnectedAt);
        Assert.AreEqual(version, webhook.ConcurrencyToken);
    }

    [TestMethod]
    public void RecordVerificationFailure_KeepsItWaiting_AndSaysWhyOnce()
    {
        // Given
        var webhook = NewWebhook();
        webhook.ClearDomainEvents();

        // When
        webhook.RecordVerificationFailure(Url, "Nothing answered at hooks.example.test.");
        webhook.RecordVerificationFailure(Url, "Nothing answered at hooks.example.test.");

        // Then
        Assert.AreEqual(WebhookConnection.Pending, webhook.Connection);
        Assert.AreEqual("Nothing answered at hooks.example.test.", webhook.ConnectionMessage);
        Assert.HasCount(1, webhook.DomainEvents!.OfType<WebhookVerificationFailedDomainEvent>());
    }

    // Why: one failed test says less than the deliveries that keep arriving, so it must not stop them.
    [TestMethod]
    public void RecordVerificationFailure_WhenConnected_KeepsItConnected()
    {
        // Given
        var webhook = Connected();

        // When
        webhook.RecordVerificationFailure(webhook.Url, "It answered 503 Service Unavailable.");

        // Then
        Assert.IsTrue(webhook.Wants(WebhookEventTypes.GroupFailed, null, []));
        Assert.AreEqual("It answered 503 Service Unavailable.", webhook.ConnectionMessage);
    }

    // Why: a new address is unproven, whatever the old one was.
    [TestMethod]
    public void Update_WithANewUrl_WaitsForItToAnswer_AndAsksForATestEvent()
    {
        // Given
        var webhook = Connected();

        // When
        webhook.Update("deploy-bot", "https://other.example.test/hooks", [WebhookEventTypes.GroupFailed], true, [], [], Person);

        // Then
        Assert.AreEqual(WebhookConnection.Pending, webhook.Connection);
        Assert.IsNull(webhook.ConnectedAt);
        Assert.IsFalse(webhook.Wants(WebhookEventTypes.GroupFailed, null, []));
        Assert.AreEqual("https://other.example.test/hooks",
            webhook.DomainEvents!.OfType<WebhookVerificationRequestedDomainEvent>().Single().Url);
    }

    [TestMethod]
    public void Update_ToWhatItIsAlready_RaisesNothing_AndKeepsItsVersion()
    {
        // Given
        var webhook = Connected();
        var version = webhook.ConcurrencyToken;

        // When
        webhook.Update(" deploy-bot ", Url, [WebhookEventTypes.GroupFailed], true, [], [], Person);

        // Then
        Assert.IsNull(webhook.DomainEvents?.FirstOrDefault());
        Assert.AreEqual(version, webhook.ConcurrencyToken);
        Assert.IsTrue(webhook.IsConnected);
    }

    [TestMethod]
    public void Update_TheEventTypesAlone_KeepsItConnected()
    {
        // Given
        var webhook = Connected();

        // When
        webhook.Update("deploy-bot", Url, [WebhookEventTypes.GroupFailed, WebhookEventTypes.CheckFailed], true, [], [], Person);

        // Then
        Assert.IsTrue(webhook.Wants(WebhookEventTypes.CheckFailed, null, []));
        Assert.IsNotNull(webhook.DomainEvents!.OfType<WebhookEventTypesChangedDomainEvent>().SingleOrDefault());
    }

    [TestMethod]
    public void Pause_StopsWhatItWants_AndPausingAgainRaisesNothing()
    {
        // Given
        var webhook = Connected();

        // When
        webhook.Pause(Person);
        webhook.Pause(Person);

        // Then
        Assert.IsFalse(webhook.Wants(WebhookEventTypes.GroupFailed, null, []));
        Assert.HasCount(1, webhook.DomainEvents!.OfType<WebhookPausedDomainEvent>());
    }

    [TestMethod]
    public void Wants_OnlyTheTypesItIsSent() =>
        Assert.IsFalse(Connected().Wants(WebhookEventTypes.GroupStarted, null, []));

    // Why: deliveries are recorded in whatever order their activities finish; an older one must not move it back.
    [TestMethod]
    public void RecordDelivered_KeepsTheLatest()
    {
        // Given
        var webhook = Connected();
        webhook.RecordDelivered(At.AddMinutes(10));

        // When
        webhook.RecordDelivered(At.AddMinutes(5));

        // Then
        Assert.AreEqual(At.AddMinutes(10), webhook.LastDeliveredAt);
        Assert.HasCount(1, webhook.DomainEvents!.OfType<WebhookDeliveredDomainEvent>());
    }

    // ── Narrowing ──

    // Why: a team narrowing its webhook to production must stop hearing of staging, or the narrowing is decoration.
    [TestMethod]
    public void Wants_NarrowedToEnvironments_OnlyWhatHappensInThem()
    {
        // Given
        var webhook = Narrowed(environments: [Production]);

        // Then
        Assert.IsTrue(webhook.Wants(WebhookEventTypes.GroupFailed, Production, [Payments]));
        Assert.IsFalse(webhook.Wants(WebhookEventTypes.GroupFailed, Staging, [Payments]));
    }

    // Why: a foundation run acts on no component or resource; let through, a webhook narrowed to payments would
    // hear of every environment's own runs.
    [TestMethod]
    public void Wants_NarrowedToSubjects_NotAnEventThatHasNone()
    {
        // Given
        var webhook = Narrowed(subjects: [Payments]);

        // Then
        Assert.IsTrue(webhook.Wants(WebhookEventTypes.GroupFailed, Production, [Payments]));
        Assert.IsFalse(webhook.Wants(WebhookEventTypes.GroupFailed, Production, [Ledger]));
        Assert.IsFalse(webhook.Wants(WebhookEventTypes.GroupFailed, Production, []));
    }

    // Why: an event in no environment cannot be in the ones a webhook is narrowed to; let through, a webhook narrowed to
    // production would hear of work that never reached it.
    [TestMethod]
    public void Wants_NarrowedToEnvironments_NotAnEventInNone()
    {
        // Given
        var webhook = Narrowed(environments: [Production]);

        // Then
        Assert.IsFalse(webhook.Wants(WebhookEventTypes.GroupCancelled, null, [Payments]));
    }

    [TestMethod]
    public void Wants_AnEventAboutSeveral_WhenAnyOfThemIsPicked()
    {
        // Given
        var webhook = Narrowed(subjects: [Queue]);

        // Then
        Assert.IsTrue(webhook.Wants(WebhookEventTypes.GroupFailed, Production, [Payments, Queue]));
        Assert.IsFalse(webhook.Wants(WebhookEventTypes.GroupFailed, Production, [Payments, Ledger]));
    }

    [TestMethod]
    public void Wants_NarrowedOnBoth_AnEventMatchingBoth()
    {
        // Given
        var webhook = Narrowed(environments: [Production], subjects: [Payments]);

        // Then
        Assert.IsTrue(webhook.Wants(WebhookEventTypes.GroupFailed, Production, [Payments]));
        Assert.IsFalse(webhook.Wants(WebhookEventTypes.GroupFailed, Staging, [Payments]));
        Assert.IsFalse(webhook.Wants(WebhookEventTypes.GroupFailed, Production, [Ledger]));
    }

    // Why: a check is about a target, credential or blueprint, which has no environment or subject; narrowed, a webhook
    // would silently stop hearing of every check.
    [TestMethod]
    public void Wants_ACheck_IsNeverNarrowed() =>
        Assert.IsTrue(Narrowed(environments: [Production], subjects: [Payments]).Wants(WebhookEventTypes.CheckFailed, null, []));

    [TestMethod]
    public void New_NarrowedToAnotherEntityType_IsRefused() =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            Narrowed(subjects: [EntityRef.To(CatalogEntityTypes.Api, Guid.CreateVersion7())]));

    [TestMethod]
    public void New_RecordsItsNarrowingOnItsEvent()
    {
        // When
        var webhook = new Webhook(
            Group, "deploy-bot", Url, SigningKey, [WebhookEventTypes.GroupFailed], includeSubgroups: true,
            [Production, Production], [Payments, Queue], Person);

        // Then
        var added = webhook.DomainEvents!.OfType<WebhookAddedDomainEvent>().Single();
        Assert.AreSequenceEqual([Production], [.. webhook.EnvironmentIds]);
        Assert.AreSequenceEqual([Payments.ToString(), Queue.ToString()], [.. added.SubjectIds]);
        Assert.Contains("narrowed to one environment, one component and one resource", added.Describe());
    }

    [TestMethod]
    public void Update_TheNarrowing_RaisesItsEvent_AndTheSameInAnotherOrderRaisesNothing()
    {
        // Given
        var webhook = Narrowed();
        var types = webhook.EventTypes.ToList();

        // When
        webhook.Update("deploy-bot", Url, types, true, [Production, Staging], [Payments], Person);
        var version = webhook.ConcurrencyToken;
        webhook.ClearDomainEvents();
        webhook.Update("deploy-bot", Url, types, true, [Staging, Production], [Payments], Person);

        // Then
        Assert.IsNull(webhook.DomainEvents?.FirstOrDefault());
        Assert.AreEqual(version, webhook.ConcurrencyToken);
        Assert.IsTrue(webhook.IsConnected);
    }

    [TestMethod]
    public void Update_ClearingTheNarrowing_SaysSo()
    {
        // Given
        var webhook = Narrowed(environments: [Production]);

        // When
        webhook.Update("deploy-bot", Url, [.. webhook.EventTypes], true, [], [], Person);

        // Then
        var changed = webhook.DomainEvents!.OfType<WebhookNarrowingChangedDomainEvent>().Single();
        Assert.IsEmpty(changed.EnvironmentIds);
        Assert.StartsWith("No longer narrowed", changed.Describe());
        Assert.IsTrue(webhook.Wants(WebhookEventTypes.GroupFailed, Staging, []));
    }

    // Why: an environment's page lists who hears of it; a webhook narrowed to components hears of none of the
    // environment's own events, and one narrowed elsewhere hears of nothing there.
    [TestMethod]
    public void HearsOf_AnEnvironment_ByItsOwnEvents()
    {
        // Given
        var environment = EntityRef.To(DeliveryEntityTypes.Environment, Production);

        // Then
        Assert.IsTrue(Narrowed().HearsOf(environment));
        Assert.IsTrue(Narrowed(environments: [Production]).HearsOf(environment));
        Assert.IsFalse(Narrowed(environments: [Staging]).HearsOf(environment));
        Assert.IsFalse(Narrowed(subjects: [Payments]).HearsOf(environment));
    }

    // Why: a component's events happen in some environment, so a webhook narrowed to production still hears of it there.
    [TestMethod]
    public void HearsOf_AComponent_InWhicheverEnvironmentsItIsNarrowedTo()
    {
        // Then
        Assert.IsTrue(Narrowed(environments: [Production]).HearsOf(Payments));
        Assert.IsTrue(Narrowed(subjects: [Payments]).HearsOf(Payments));
        Assert.IsFalse(Narrowed(subjects: [Ledger]).HearsOf(Payments));
    }

    [TestMethod]
    public void HearsOf_Nothing_WhenSentOnlyChecks()
    {
        // Given
        var webhook = NewWebhook(WebhookEventTypes.CheckFailed);

        // Then
        Assert.IsFalse(webhook.HearsOf(Payments));
        Assert.IsFalse(webhook.HearsOf(EntityRef.To(DeliveryEntityTypes.Environment, Production)));
    }
}
