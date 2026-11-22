using System.Net;
using System.Text.Json;
using Lembos.Platform.Worker.Tests.Workflows.DirectorySync;
using Lembos.Platform.Worker.Workflows.Notifications;
using Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Tests.Workflows.Notifications;

/// <summary>Posting to Slack as the platform's app, and what a refusal comes to (ADR019).</summary>
[TestClass]
public class SlackPostingTests
{
    public TestContext TestContext { get; set; } = null!;

    private static SlackPoster Poster(DirectoryApi slack) => new(new Clients(slack), new Tokens());

    private static OwedDelivery Delivery(string? settlement = null, string? settledAs = null) =>
        new(Guid.CreateVersion7(), new SlackTo("C0CD7UZJ0DV"), "The plan for cart-service needs approval",
            "Planned & waiting <for> you", "/go?type=run", "Pending", null, "Posted here because this channel receives approvals.",
            "Plan approval", "Warning", settlement, SettlementSeverity: settledAs);

    private static string Json(SlackMessage message) =>
        JsonSerializer.Serialize(new { message.Blocks, message.Attachments });

    // Why: the timestamp and the conversation Slack answers with are what an answer edits later — a direct message's
    // conversation is not the member id it was sent to.
    [TestMethod]
    public async Task APost_IsSentWithTheIssuedToken_AndAnswersWhereItWent()
    {
        var slack = new DirectoryApi().On("chat.postMessage", () => DirectoryApi.Json(
            """{"ok": true, "channel": "D0123", "ts": "1730390400.000100"}"""));

        var post = await Poster(slack).PostAsync(
            "U0CDGU8NH99", SlackMessages.Notification(Delivery(), "https://portal.test/go"), TestContext.CancellationToken);

        Assert.AreEqual(new SlackPost("D0123", "1730390400.000100"), post);
        Assert.AreEqual("Bearer xoxb-test", slack.Requests[0].Headers.Authorization!.ToString());
    }

    // Why: a channel the app is not in answers the same on every attempt; a day of retries would only delay the
    // destination saying what to do about it.
    [TestMethod]
    public async Task AChannelTheAppIsNotIn_IsRefusedForGood_SayingToInviteIt()
    {
        var slack = new DirectoryApi().On("chat.postMessage", () => DirectoryApi.Json("""{"ok": false, "error": "not_in_channel"}"""));

        var refused = await Assert.ThrowsExactlyAsync<ApplicationFailureException>(() => Poster(slack).PostAsync(
            "C0CD7UZJ0DV", new SlackMessage("text", []), TestContext.CancellationToken));

        Assert.IsTrue(refused.NonRetryable);
        Assert.Contains("invite", refused.Message);
    }

    // Why: a rate limit clears on its own, so it is left to the retries rather than recorded as a failure.
    [TestMethod]
    public async Task ARateLimit_IsRetried()
    {
        var slack = new DirectoryApi().On("chat.postMessage", () => new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => Poster(slack).PostAsync(
            "C0CD7UZJ0DV", new SlackMessage("text", []), TestContext.CancellationToken));
    }

    // Why: a summary is the platform's text, not Slack markup — "<for>" would otherwise vanish as a link Slack cannot read.
    [TestMethod]
    public void AMessage_EscapesWhatSlackReadsAsMarkup_AndFlagsWhatWaits()
    {
        var text = Json(SlackMessages.Notification(Delivery(), "https://portal.test/go"));

        Assert.Contains("Planned \\u0026amp; waiting \\u0026lt;for\\u0026gt; you", text);
        Assert.Contains(":large_yellow_circle:", text);
        Assert.Contains("#D97706", text);
    }

    // Why: Slack sends a button's click to the app, and Lembos takes none from Slack — a button would open the page and
    // still show the reader a warning that the app did not answer.
    [TestMethod]
    public void TheWayIn_IsALink_NotAButtonSlackWouldCallTheAppAbout()
    {
        var text = Json(SlackMessages.Notification(Delivery(), "https://portal.test/go"));

        Assert.Contains("\\u003Chttps://portal.test/go|Open in Lembos", text);
        Assert.DoesNotContain("\"button\"", text);
    }

    // Why: answered, the post must stop asking — a second person sent to approve what was approved is the failure.
    [TestMethod]
    public void AnAnsweredMessage_SaysTheAnswer_InsteadOfTheFlag()
    {
        var text = Json(SlackMessages.Notification(Delivery("Approved", "Success"), "https://portal.test/go"));

        Assert.Contains(":white_check_mark:", text);
        Assert.Contains("*Approved*", text);
        Assert.Contains("~Planned", text);
        Assert.DoesNotContain(":large_yellow_circle:", text);
        Assert.AreEqual("The plan for cart-service needs approval — Approved", SlackMessages.Text(Delivery("Approved")));
    }

    // Why: a rejection marked with a tick reads as approved to whoever scans the channel.
    [TestMethod]
    public void ARejection_IsMarkedAsOneEnding_NotWithTheTickAnApprovalGets()
    {
        var text = Json(SlackMessages.Notification(Delivery("Rejected: too risky", "Error"), "https://portal.test/go"));

        Assert.Contains(":x:", text);
        Assert.Contains("#E5484D", text);
        Assert.DoesNotContain(":white_check_mark:", text);
    }

    // Why: a code still on show once entered reads as a channel waiting to be connected, and one replaced by a newer
    // code would be typed in and refused.
    [TestMethod]
    public void ASpentCode_IsReplacedBySayingWhatBecameOfIt()
    {
        var connected = Json(SlackMessages.CodeSettled(forGroup: true, connected: true));
        var replaced = Json(SlackMessages.CodeSettled(forGroup: false, connected: false));

        Assert.Contains("Connected", connected);
        Assert.Contains("#45A557", connected);
        Assert.Contains("Code replaced", replaced);
        Assert.Contains("CONNECT YOUR SLACK", replaced);
    }

    private sealed class Clients(DirectoryApi slack) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => slack.Client();
    }

    private sealed class Tokens : ISlackTokens
    {
        public Task<string> TokenAsync(CancellationToken ct) => Task.FromResult("xoxb-test");
    }
}
