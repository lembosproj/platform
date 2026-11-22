using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Workflows.Notifications;
using Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;
using Lembos.ServiceDefaults.Temporal;
using Temporalio.Converters;

namespace Lembos.Platform.Worker.Tests.Workflows.Notifications;

/// <summary>
/// Where a message goes, and what Slack or Teams holds once it went: each by its type, never by the shape of an id.
/// </summary>
[TestClass]
public class SendToTests
{
    private static readonly IPayloadConverter Converter = TemporalPayloads.DataConverter.PayloadConverter;

    private static T RoundTrip<T>(T value) => Converter.ToValue<T>(Converter.ToPayload(value));

    // Why: a person's Teams and a Teams channel are posted to differently — a chat the bot opens, a thread it starts — and
    // a Slack member and channel the same way. Read from the address's type, a person whose id is not a GUID still gets
    // a chat, and a channel whose id is never gets a thread opened as if it were a person.
    [TestMethod]
    public void EachAddress_IsSentAsItsTypeSays()
    {
        Assert.AreEqual(new MailTo("ada@example.test"), NotificationActivities.SendToOf(new AccountEmailStub("ada@example.test")));
        Assert.AreEqual(new MailTo("checkout@example.test"), NotificationActivities.SendToOf(new EmailStub("checkout@example.test")));
        Assert.AreEqual(new SlackTo("U0CDGU8NH99"), NotificationActivities.SendToOf(new SlackMemberStub("U0CDGU8NH99")));
        Assert.AreEqual(new SlackTo("C0CD7UZJ0DV"), NotificationActivities.SendToOf(new SlackChannelStub("C0CD7UZJ0DV")));
        Assert.AreEqual(new TeamsPersonTo("6e1d3c9a"), NotificationActivities.SendToOf(new TeamsUserStub("6e1d3c9a")));
        Assert.AreEqual(new TeamsChannelTo("19:a1b2@thread.tacv2"), NotificationActivities.SendToOf(new TeamsChannelStub("19:a1b2@thread.tacv2")));
    }

    // Why: an account no longer active has no address to mail. Read as somewhere, the message would go to nobody's
    // inbox and be recorded as sent.
    [TestMethod]
    public void AnAccountsEmail_WithNoAddress_GoesNowhere() =>
        Assert.IsNull(NotificationActivities.SendToOf(new AccountEmailStub(null)));

    [TestMethod]
    public void WhatWasPosted_IsThePostOfTheChannelItWentTo()
    {
        Assert.AreEqual(new SlackPost("D0123", "1730390400.000100"),
            NotificationActivities.PostOf(new SlackTo("U0CDGU8NH99"), "D0123", "1730390400.000100"));
        Assert.AreEqual(new TeamsPost("a:1xYz", "1:1qJ9pZ"),
            NotificationActivities.PostOf(new TeamsPersonTo("6e1d3c9a"), "a:1xYz", "1:1qJ9pZ"));
        Assert.IsNull(NotificationActivities.PostOf(new MailTo("ada@example.test"), "x", "y"));
        Assert.IsNull(NotificationActivities.PostOf(new SlackTo("C0CD7UZJ0DV"), null, null));
    }

    // Why: what an activity is handed crosses into workflow history as JSON. A post or an address that came back as its
    // base type — or not at all — would edit nothing, or fail every attempt, and only a running worker would show it.
    [TestMethod]
    public void ADeliveryAndWhatWasPosted_SurviveThePayloadConverter_AsTheirOwnTypes()
    {
        // Given
        var delivery = new OwedDelivery(
            Guid.CreateVersion7(), new TeamsChannelTo("19:a1b2@thread.tacv2"), "Title", "Summary", "/go", "Pending", null,
            "Because", "Plan approval", "Warning", "Approved", new TeamsPost("19:a1b2@thread.tacv2;messageid=1", "1"), "Success");
        var record = new DeliveryRecord(Guid.CreateVersion7(), "Sent", Post: new SlackPost("D0123", "1730390400.000100"));
        var code = new CodePost(Guid.CreateVersion7(), new TeamsPost("a:1xYz", "1:1qJ9pZ"));

        // Then
        Assert.AreEqual(delivery, RoundTrip(delivery));
        Assert.AreEqual(record, RoundTrip(record));
        Assert.AreEqual(code, RoundTrip(code));
        Assert.AreEqual(new SentCode(true, new SlackPost("C1", "2")), RoundTrip(new SentCode(true, new SlackPost("C1", "2"))));
    }

    // What the Orchestrator answers, one record per type of address, as the generated client reads it.
    private sealed record AccountEmailStub(string? Address) : ISendToAccountEmail, ISendToFields
    {
        public string Type => "AccountEmail";
    }

    private sealed record EmailStub(string Email) : ISendToEmail, ISendToFields
    {
        public string Type => "Email";
    }

    private sealed record SlackMemberStub(string MemberId) : ISendToSlackMember, ISendToFields
    {
        public string Type => "SlackMember";
    }

    private sealed record SlackChannelStub(string ChannelId) : ISendToSlackChannel, ISendToFields
    {
        public string Type => "SlackChannel";
    }

    private sealed record TeamsUserStub(string ObjectId) : ISendToTeamsUser, ISendToFields
    {
        public string Type => "TeamsUser";
    }

    private sealed record TeamsChannelStub(string ChannelId) : ISendToTeamsChannel, ISendToFields
    {
        public string Type => "TeamsChannel";
    }
}
