using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Organization;

/// <summary>
/// Where notifications go besides the inbox: a person's own email, connected at once, and a group's address, connected
/// by the code sent to it (ADR019).
/// </summary>
[TestClass]
public class NotificationDestinationTests
{
    private static readonly Guid Group = Guid.CreateVersion7();
    private static readonly Guid Person = Guid.CreateVersion7();
    private static readonly DateTimeOffset At = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    private static NotificationDestination GroupEmail(bool includeSubgroups = true) =>
        NotificationDestination.ForGroup(
            Group, new EmailAddress("Checkout@Example.test"), [NotificationTopic.InstanceWorkFailed], includeSubgroups, Person);

    private static NotificationDestination Connected()
    {
        var destination = GroupEmail();
        destination.IssueCode("123456", At);
        destination.Connect("123456", At.AddMinutes(1), Person);
        destination.ClearDomainEvents();
        return destination;
    }

    [TestMethod]
    public void PersonalEmail_IsConnectedAtOnce_ToTheAccountsOwnAddress()
    {
        // When
        var destination = NotificationDestination.PersonalEmail(Person, NotificationDestination.DefaultPersonalTopics, null);

        // Then
        Assert.IsTrue(destination.IsConnected);
        Assert.IsInstanceOfType<AccountEmailAddress>(destination.Address);
        Assert.IsNull(destination.Address.To);
        Assert.IsTrue(destination.Wants(NotificationTopic.PlanApprovalNeeded));
        Assert.IsFalse(destination.Wants(NotificationTopic.InstanceWorkFailed));
    }

    // Why: a group's address is somebody else's until proven otherwise; sending a team's notifications there before
    // anybody answered could hand them to a stranger.
    [TestMethod]
    public void ForGroup_WaitsForItsCode_AndAsksForOneToBeSent()
    {
        // When
        var destination = GroupEmail();

        // Then
        Assert.IsFalse(destination.IsConnected);
        Assert.IsFalse(destination.Wants(NotificationTopic.InstanceWorkFailed));
        Assert.AreEqual(new EmailAddress("checkout@example.test"), destination.Address);
        Assert.AreEqual(destination.Id,
            destination.DomainEvents!.OfType<NotificationDestinationConnectRequestedDomainEvent>().Single().EntityId);
    }

    [TestMethod]
    public void Connect_WithTheCodeSent_StartsSending_AndForgetsTheCode()
    {
        // Given
        var destination = GroupEmail();
        destination.IssueCode("123456", At);

        // When
        destination.Connect(" 123456 ", At.AddHours(1), Person);

        // Then
        Assert.IsTrue(destination.Wants(NotificationTopic.InstanceWorkFailed));
        Assert.IsNull(destination.CodeHash);
        Assert.IsNotNull(destination.DomainEvents!.OfType<NotificationDestinationConnectedDomainEvent>().SingleOrDefault());
    }

    // Why: entering a code trims it. A code issued with spaces around it was hashed untrimmed, so no entry of it could
    // ever match, and the address could never be connected.
    [TestMethod]
    public void ACodeIssuedWithSpaces_IsConnectedByTheCodeWithout()
    {
        // Given
        var destination = GroupEmail();
        destination.IssueCode(" 123456 ", At);

        // When
        destination.Connect("123456", At.AddMinutes(1), Person);

        // Then
        Assert.IsNull(destination.CodeHash);
    }

    [TestMethod]
    public void IssueCode_KeepsOnlyItsHash()
    {
        // Given
        var destination = GroupEmail();

        // When
        destination.IssueCode("123456", At);

        // Then
        Assert.AreNotEqual("123456", destination.CodeHash);
        Assert.AreEqual(At + NotificationDestination.CodeLifetime, destination.CodeExpiresAt);
    }

    [TestMethod]
    public void Connect_WithAnotherCode_IsRefused()
    {
        // Given
        var destination = GroupEmail();
        destination.IssueCode("123456", At);

        // When
        var connect = () => destination.Connect("654321", At.AddMinutes(1), Person);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(connect);
        Assert.IsFalse(destination.IsConnected);
    }

    // Why: a code that never expires is a password written to an inbox once and valid for ever.
    [TestMethod]
    public void Connect_OnceTheCodeHasExpired_IsRefused()
    {
        // Given
        var destination = GroupEmail();
        destination.IssueCode("123456", At);

        // When
        var connect = () => destination.Connect("123456", At + NotificationDestination.CodeLifetime + TimeSpan.FromSeconds(1), Person);

        // Then
        Assert.ThrowsExactly<OrchestratorDomainException>(connect);
    }

    [TestMethod]
    public void Connect_BeforeAnyCodeWasSent_IsRefused() =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() => GroupEmail().Connect("123456", At, Person));

    [TestMethod]
    public void IssueCode_OnceConnected_IsRefused() =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() => Connected().IssueCode("123456", At));

    [TestMethod]
    public void Pause_StopsSending_UntilResumed()
    {
        // Given
        var destination = Connected();

        // When
        destination.Pause(Person);

        // Then
        Assert.IsFalse(destination.Wants(NotificationTopic.InstanceWorkFailed));
        destination.Resume(Person);
        Assert.IsTrue(destination.Wants(NotificationTopic.InstanceWorkFailed));
    }

    [TestMethod]
    public void ReplaceTopics_WithTheSameTopics_RaisesNothing()
    {
        // Given
        var destination = Connected();
        var token = destination.ConcurrencyToken;

        // When
        destination.ReplaceTopics([NotificationTopic.InstanceWorkFailed], Person);

        // Then
        Assert.IsEmpty(destination.DomainEvents ?? []);
        Assert.AreEqual(token, destination.ConcurrencyToken);
    }

    // ── Slack ──

    // Why: a code left showing once it was entered reads as a channel still waiting for somebody to connect it.
    [TestMethod]
    public void Connect_WithAPostedCode_AsksForItsPostToSaySo()
    {
        // Given
        var destination = GroupEmail();
        destination.IssueCode("123456", At);
        destination.RecordCodePost("C0CD7UZJ0DV", "1730390400.000100");

        // When
        destination.Connect("123456", At.AddMinutes(1), Person);

        // Then
        var settled = destination.DomainEvents!.OfType<NotificationDestinationCodePostSettledDomainEvent>().Single();
        Assert.IsTrue(settled.Connected);
        Assert.AreEqual("1730390400.000100", settled.PostedAs);
        Assert.AreEqual(nameof(DestinationOwner.Group), settled.OwnerType);
        Assert.AreEqual(destination.Channel.ToString(), settled.Channel);
    }

    // Why: the code typed in before the Worker said where it posted it is the same code; its post is owed the edit too.
    [TestMethod]
    public void RecordCodePost_OnceConnected_AsksForThatPostToSaySo()
    {
        // Given
        var destination = GroupEmail();
        destination.IssueCode("123456", At);
        destination.Connect("123456", At.AddMinutes(1), Person);
        destination.ClearDomainEvents();

        // When
        destination.RecordCodePost("C0CD7UZJ0DV", "1730390400.000100");

        // Then
        var settled = destination.DomainEvents!.OfType<NotificationDestinationCodePostSettledDomainEvent>().Single();
        Assert.IsTrue(settled.Connected);
        Assert.AreEqual("1730390400.000100", settled.PostedAs);
    }

    // Why: only the latest code works; an earlier one left on show would be typed in and refused.
    [TestMethod]
    public void RecordCodePost_ForANewerCode_AsksForTheEarlierPostToSayItWasReplaced()
    {
        // Given
        var destination = GroupEmail();
        destination.RecordCodePost("C0CD7UZJ0DV", "1730390400.000100");
        destination.ClearDomainEvents();

        // When
        destination.RecordCodePost("C0CD7UZJ0DV", "1730390500.000200");

        // Then
        var settled = destination.DomainEvents!.OfType<NotificationDestinationCodePostSettledDomainEvent>().Single();
        Assert.IsFalse(settled.Connected);
        Assert.AreEqual("1730390400.000100", settled.PostedAs);
        Assert.AreEqual("1730390500.000200", destination.CodePostedAs);
    }

    [TestMethod]
    public void RecordCodePost_ForTheSamePost_RaisesNothing()
    {
        // Given
        var destination = GroupEmail();
        destination.RecordCodePost("C0CD7UZJ0DV", "1730390400.000100");
        destination.ClearDomainEvents();

        // When
        destination.RecordCodePost("C0CD7UZJ0DV", "1730390400.000100");

        // Then
        Assert.IsEmpty(destination.DomainEvents ?? []);
    }

    // Why: anybody can type anybody's member id. Connected at once, it would send one person's notifications — runs
    // waiting for approval, failures in what they answer for — to another person's direct messages.
    [TestMethod]
    public void PersonalSlack_WaitsForTheCodeSentThere()
    {
        // When
        var destination = NotificationDestination.ForPerson(
            Person, new SlackMemberAddress("u0cdgu8nh99", "Ada Lovelace"), NotificationDestination.DefaultPersonalTopics, Person);

        // Then
        Assert.IsFalse(destination.IsConnected);
        Assert.AreEqual(new SlackMemberAddress("U0CDGU8NH99", "Ada Lovelace"), destination.Address);
        Assert.AreEqual("U0CDGU8NH99", destination.DomainEvents!.OfType<NotificationDestinationConnectRequestedDomainEvent>().Single().Address);
    }

    // Why: whose an address is decides what it reaches. A group given a person's Slack would post a team's notifications
    // to one person, and a person given a channel would share their own with everybody in it.
    [TestMethod]
    public void AnAddress_OfTheOtherOwner_IsRefused()
    {
        // When
        Action personGivenAChannel = () => NotificationDestination.ForPerson(
            Person, new SlackChannelAddress("C0CD7UZJ0DV"), NotificationDestination.DefaultPersonalTopics, Person);
        Action groupGivenAnAccount = () => NotificationDestination.ForGroup(
            Group, new AccountEmailAddress(), [NotificationTopic.InstanceWorkFailed], includeSubgroups: true, Person);

        // Then
        Assert.Contains("A person's destination", Assert.ThrowsExactly<OrchestratorDomainException>(personGivenAChannel).Message);
        Assert.Contains("A group's destination", Assert.ThrowsExactly<OrchestratorDomainException>(groupGivenAnAccount).Message);
    }

    // Why: a name is what a channel was called when it was added. Compared with it, the same channel added again after a
    // rename would be a second destination, and every message would be posted there twice.
    [TestMethod]
    public void TheSamePlace_IsTheSame_WhateverItWasCalled()
    {
        // Then
        Assert.IsTrue(new SlackChannelAddress("C0CD7UZJ0DV", "#alerts").IsSamePlaceAs(new SlackChannelAddress("c0cd7uzj0dv", "#platform-alerts")));
        Assert.IsFalse(new SlackChannelAddress("C0CD7UZJ0DV").IsSamePlaceAs(new SlackChannelAddress("C0CD7UZJ0DW")));
        Assert.IsTrue(new AccountEmailAddress().IsSamePlaceAs(new AccountEmailAddress()));
    }

    [TestMethod]
    [DataRow(DestinationOwner.Person, "U0CDGU8NH99")]
    [DataRow(DestinationOwner.Person, "W012ABCDE")]
    [DataRow(DestinationOwner.Group, "C0CD7UZJ0DV")]
    [DataRow(DestinationOwner.Group, "G01ABCDEF")]
    public void ASlackId_OfItsOwnersKind_IsKept(DestinationOwner owner, string id) =>
        Assert.AreEqual(id, Slack(owner, id.ToLowerInvariant()).To);

    // Why: a channel's name is not its id — renamed, it would stop being found — and a member id where a channel is
    // asked for would post a team's notifications to one person.
    [TestMethod]
    [DataRow(DestinationOwner.Group, "#platform-alerts")]
    [DataRow(DestinationOwner.Group, "U0CDGU8NH99")]
    [DataRow(DestinationOwner.Person, "C0CD7UZJ0DV")]
    [DataRow(DestinationOwner.Person, "ada@example.test")]
    public void AnythingElse_IsRefused_SayingWhereTheIdIs(DestinationOwner owner, string address) =>
        Assert.Contains("Slack", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => Slack(owner, address)).Message);

    // ── Teams ──

    // Why: anybody can type anybody's email. Connected at once, it would send one person's notifications to another
    // person's chat with the bot — so it waits for the code sent there, as their Slack does.
    [TestMethod]
    public void PersonalTeams_WaitsForTheCodeSentThere_ByTheirObjectId()
    {
        // When
        var destination = NotificationDestination.ForPerson(
            Person, new TeamsUserAddress("6E1D3C9A-0B2F-4D8E-A1C3-5F7B9D2E4A6C", "Ada Lovelace"),
            NotificationDestination.DefaultPersonalTopics, Person);

        // Then
        Assert.IsFalse(destination.IsConnected);
        Assert.AreEqual(NotificationChannel.Teams, destination.Channel);
        Assert.AreEqual(new TeamsUserAddress("6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c", "Ada Lovelace"), destination.Address);
        Assert.AreEqual(destination.Address.To, destination.DomainEvents!.OfType<NotificationDestinationConnectRequestedDomainEvent>().Single().Address);
    }

    // Why: Teams' thread ids are matched as Teams wrote them, against what the Bot Connector lists — a copy changed in
    // case would be a channel it could not find.
    [TestMethod]
    [DataRow("19:a1B2c3D4e5F6a7B8c9D0e1F2a3B4c5D6@thread.tacv2")]
    [DataRow("19:skypespaces_dd1e128ffa85453ab1f3015468e979d5@thread.skype")]
    public void ATeamsChannelId_IsKeptAsGiven(string id) =>
        Assert.AreEqual(id, new TeamsChannelAddress($" {id} ").ChannelId);

    // Why: a chat's id, a team's GUID or a person's where a channel is asked for would post a team's notifications
    // somewhere nobody chose, or nowhere at all.
    [TestMethod]
    [DataRow(DestinationOwner.Group, "6e1d3c9a-0b2f-4d8e-a1c3-5f7b9d2e4a6c", "channel id")]
    [DataRow(DestinationOwner.Group, "19:meeting_abc@thread.v2", "channel id")]
    [DataRow(DestinationOwner.Group, "#platform-alerts", "channel id")]
    [DataRow(DestinationOwner.Person, "ada@example.test", "object id")]
    [DataRow(DestinationOwner.Person, "19:a1b2@thread.tacv2", "object id")]
    public void AnythingElseForTeams_IsRefused_SayingHowItIsFound(DestinationOwner owner, string address, string expected) =>
        Assert.Contains(expected, Assert.ThrowsExactly<OrchestratorDomainException>(
            () => owner == DestinationOwner.Person ? new TeamsUserAddress(address) : new TeamsChannelAddress(address)).Message);

    private static NotificationAddress Slack(DestinationOwner owner, string id) =>
        owner == DestinationOwner.Person ? new SlackMemberAddress(id) : new SlackChannelAddress(id);
}

/// <summary>One notification owed to one destination, and how sending it went (ADR019).</summary>
[TestClass]
public class NotificationDeliveryTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);

    private static NotificationDelivery Owed() =>
        new(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), NotificationTopic.InstanceWorkFailed,
            "The run for cart-service failed", "Failed: the plan could not be applied",
            new NotificationPage("component", Guid.CreateVersion7(), "cart-service"), At);

    [TestMethod]
    public void Owing_AsksForItToBeSent()
    {
        // When
        var delivery = Owed();

        // Then
        Assert.AreEqual(DeliveryStatus.Pending, delivery.Status);
        Assert.AreEqual(delivery.Id, delivery.DomainEvents!.OfType<NotificationDeliveryOwedDomainEvent>().Single().EntityId);
    }

    // Why: Temporal delivers an activity at least once, so a send reported twice — or a failure reported after the
    // retry that succeeded — must leave it sent.
    [TestMethod]
    public void Record_OnceSent_StaysSent()
    {
        // Given
        var delivery = Owed();
        delivery.Record(DeliveryStatus.Sent, null, At);

        // When
        delivery.Record(DeliveryStatus.Failed, "connection reset", At.AddMinutes(1));

        // Then
        Assert.AreEqual(DeliveryStatus.Sent, delivery.Status);
        Assert.AreEqual(1, delivery.Attempts);
        Assert.IsNull(delivery.LastError);
    }

    [TestMethod]
    public void Record_Failed_KeepsWhy_AndCanStillBeSent()
    {
        // Given
        var delivery = Owed();
        delivery.Record(DeliveryStatus.Failed, "relay unavailable", At);

        // When
        delivery.Record(DeliveryStatus.Sent, null, At.AddMinutes(1));

        // Then
        Assert.AreEqual(DeliveryStatus.Sent, delivery.Status);
        Assert.AreEqual(2, delivery.Attempts);
        Assert.AreEqual(At.AddMinutes(1), delivery.SentAt);
    }

    [TestMethod]
    public void Record_Skipped_KeepsWhy_AndIsFinal()
    {
        // Given
        var delivery = Owed();

        // When
        delivery.Record(DeliveryStatus.Skipped, "The recipient's account is no longer active.", At);
        delivery.Record(DeliveryStatus.Sent, null, At.AddMinutes(1));

        // Then
        Assert.AreEqual(DeliveryStatus.Skipped, delivery.Status);
        Assert.AreEqual("The recipient's account is no longer active.", delivery.LastError);
    }

    [TestMethod]
    public void Record_AsPending_IsRefused() =>
        Assert.ThrowsExactly<OrchestratorDomainException>(() => Owed().Record(DeliveryStatus.Pending, null, At));

    // ── Settling ──

    private static NotificationDelivery Posted()
    {
        var delivery = Owed();
        delivery.Record(DeliveryStatus.Sent, null, At, postedIn: "C0CD7UZJ0DV", postedAs: "1730390400.000100");
        delivery.ClearDomainEvents();
        return delivery;
    }

    // Why: a channel that still asks "approval needed" after the run was approved sends a second person to approve it.
    [TestMethod]
    public void Settle_APostedDelivery_AsksForItsPostToBeEdited()
    {
        // Given
        var delivery = Posted();

        // When
        delivery.Settle("Approved", At.AddMinutes(5));

        // Then
        Assert.AreEqual("Approved", delivery.Settlement);
        Assert.AreEqual("1730390400.000100", delivery.PostedAs);
        Assert.AreEqual(delivery.Id, delivery.DomainEvents!.OfType<NotificationDeliverySettledDomainEvent>().Single().EntityId);
    }

    [TestMethod]
    public void Settle_WithTheSameAnswer_EditsNothingAgain()
    {
        // Given
        var delivery = Posted();
        delivery.Settle("Approved", At.AddMinutes(5));
        delivery.ClearDomainEvents();

        // When
        delivery.Settle("Approved", At.AddMinutes(6));

        // Then
        Assert.IsEmpty(delivery.DomainEvents?.OfType<NotificationDeliverySettledDomainEvent>() ?? []);
    }

    // Why: the inbox keeps the first answer; a message overwritten by a later one would tell the approver "Approved"
    // where their inbox says "You approved".
    [TestMethod]
    public void Settle_WithAnotherAnswer_KeepsTheFirst()
    {
        // Given
        var delivery = Posted();
        delivery.Settle("You approved", At.AddMinutes(5));
        delivery.ClearDomainEvents();

        // When
        delivery.Settle("Approved", At.AddMinutes(5));

        // Then
        Assert.AreEqual("You approved", delivery.Settlement);
        Assert.IsEmpty(delivery.DomainEvents?.OfType<NotificationDeliverySettledDomainEvent>() ?? []);
    }

    // Why: an email cannot be edited, and one not yet sent goes out as answered — kept either way, owed no edit.
    [TestMethod]
    public void Settle_WhatWasNotPosted_KeepsTheAnswer_AndOwesNoEdit()
    {
        // Given
        var delivery = Owed();
        delivery.ClearDomainEvents();

        // When
        delivery.Settle("Recovered", At.AddMinutes(5));

        // Then
        Assert.AreEqual("Recovered", delivery.Settlement);
        Assert.IsEmpty(delivery.DomainEvents?.OfType<NotificationDeliverySettledDomainEvent>() ?? []);
    }
}
