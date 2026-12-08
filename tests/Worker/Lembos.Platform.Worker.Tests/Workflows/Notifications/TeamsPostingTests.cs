using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tests.Workflows.DirectorySync;
using Lembos.Platform.Worker.Workflows.Notifications;
using Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;
using StrawberryShake;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Tests.Workflows.Notifications;

/// <summary>Posting to Teams as the platform's bot, through the Bot Connector, and what a refusal comes to (ADR019).</summary>
[TestClass]
public class TeamsPostingTests
{
    private const string Connector = "https://smba.trafficmanager.net/teams/";
    private const string AppId = "0b6c4c1e-1f53-4a52-9d6e-2f8a7c1d9e01";
    private const string TenantId = "72f988bf-86f1-41af-91ab-2d7cd011db47";
    private const string ChannelId = "19:4a95f7d8db4c4e7fae857bcebe0623e6@thread.tacv2";
    private const string PersonId = "29f1c6a3-5b7d-4e8f-a1b2-c3d4e5f60718";

    private readonly List<JsonNode> _sent = [];

    public TestContext TestContext { get; set; } = null!;

    private static TeamsPoster Poster(DirectoryApi teams) => new(new Clients(teams), new Tokens());

    private static OwedDelivery Delivery(string? settlement = null, string? settledAs = null, string severity = "Warning") =>
        new(Guid.CreateVersion7(), new TeamsChannelTo(ChannelId), "The plan for cart_service needs **approval**",
            "Planned & waiting [for] you", "/go?type=run", "Pending", null, "Posted here because this channel receives approvals.",
            "Plan approval", severity, settlement, SettlementSeverity: settledAs);

    /// <summary>Answers <paramref name="method"/> calls whose path ends so, keeping each body sent.</summary>
    private DirectoryApi On(DirectoryApi teams, HttpMethod method, string pathEnd, Func<HttpResponseMessage> respond) =>
        teams.On(
            request => request.Method == method && request.RequestUri!.AbsolutePath.EndsWith(pathEnd, StringComparison.Ordinal),
            request =>
            {
                _sent.Add(JsonNode.Parse(request.Content!.ReadAsStream(TestContext.CancellationToken))!);
                return respond();
            });

    private static HttpResponseMessage Refusal(HttpStatusCode status, string code, string message) =>
        new(status) { Content = new StringContent($$$"""{"error": {"code": "{{{code}}}", "message": "{{{message}}}"}}""") };

    private static JsonNode Card(TeamsMessage message) => message.Activity()["attachments"]![0]!["content"]!;

    /// <summary>Every text run in the card, in order.</summary>
    private static List<JsonNode> Runs(JsonNode node) => node switch
    {
        JsonObject run when (string?)run["type"] == "TextRun" => [run],
        JsonObject obj => [.. obj.SelectMany(property => property.Value is null ? [] : Runs(property.Value))],
        JsonArray array => [.. array.SelectMany(item => item is null ? [] : Runs(item))],
        _ => []
    };

    private static JsonNode Box(TeamsMessage message) => Card(message)["body"]!.AsArray().Single(item => (string?)item!["type"] == "Container")!;

    private static string Texts(TeamsMessage message) => string.Join("\n", Runs(Card(message)).Select(run => (string?)run["text"]));

    // Why: the thread's conversation and the activity Teams answers with are what an answer edits later — a channel id
    // alone names no post, and a post in the wrong tenant or as another bot is refused.
    [TestMethod]
    public async Task AChannelPost_OpensAThreadAsTheBot_AndAnswersWhereItWent()
    {
        var teams = On(new DirectoryApi(), HttpMethod.Post, "/v3/conversations", () => DirectoryApi.Json(
            $$"""{"id": "{{ChannelId}};messageid=1730390400000", "activityId": "1730390400000"}"""));

        var post = await Poster(teams).PostInChannelAsync(
            ChannelId, TeamsMessages.Notification(Delivery(), "https://portal.test/go"), TestContext.CancellationToken);

        Assert.AreEqual(new TeamsPost($"{ChannelId};messageid=1730390400000", "1730390400000"), post);
        Assert.AreEqual($"{Connector}v3/conversations", teams.Requests[0].RequestUri!.AbsoluteUri);
        Assert.AreEqual("Bearer teams-test", teams.Requests[0].Headers.Authorization!.ToString());

        var body = _sent[0];
        Assert.IsTrue((bool)body["isGroup"]!);
        Assert.AreEqual(AppId, (string?)body["bot"]!["id"]);
        Assert.AreEqual(ChannelId, (string?)body["channelData"]!["channel"]!["id"]);
        Assert.AreEqual(TenantId, (string?)body["channelData"]!["tenant"]!["id"]);
        Assert.AreEqual(TenantId, (string?)body["tenantId"]);
        Assert.AreEqual("application/vnd.microsoft.card.adaptive", (string?)body["activity"]!["attachments"]![0]!["contentType"]);
    }

    // Why: a person is reached in their chat with the bot, which has to be opened first — sending to their object id as
    // a conversation is refused, and the chat's id, not theirs, is what an edit names.
    [TestMethod]
    public async Task APerson_IsMessagedInTheirChatWithTheBot_OpenedFirst()
    {
        var teams = new DirectoryApi();
        On(teams, HttpMethod.Post, "/activities", () => DirectoryApi.Json("""{"id": "1:1qJ9pZ"}"""));
        On(teams, HttpMethod.Post, "/v3/conversations", () => DirectoryApi.Json("""{"id": "a:1xYz"}"""));

        var post = await Poster(teams).PostToPersonAsync(
            PersonId, TeamsMessages.Notification(Delivery(), "https://portal.test/go"), TestContext.CancellationToken);

        Assert.AreEqual(new TeamsPost("a:1xYz", "1:1qJ9pZ"), post);
        Assert.AreEqual(PersonId, (string?)_sent[0]["members"]![0]!["id"]);
        Assert.AreEqual(TenantId, (string?)_sent[0]["channelData"]!["tenant"]!["id"]);
        Assert.IsNull(_sent[0]["activity"], "The chat is opened empty; the message goes into it.");
        Assert.AreEqual($"{Connector}v3/conversations/a%3A1xYz/activities", teams.Requests[1].RequestUri!.AbsoluteUri);
        Assert.AreEqual("message", (string?)_sent[1]["type"]);
    }

    // Why: an edit replaces the activity whole, at the conversation and id the post answered with — escaped, because a
    // thread's id carries characters a path reads as its own.
    [TestMethod]
    public async Task AnEdit_ReplacesThePostWhereItIs()
    {
        var teams = On(new DirectoryApi(), HttpMethod.Put, "/activities/1730390400000", () => DirectoryApi.Json("""{"id": "1730390400000"}"""));

        await Poster(teams).UpdateAsync(
            new TeamsPost($"{ChannelId};messageid=1730390400000", "1730390400000"),
            TeamsMessages.Notification(Delivery("Approved", "Success"), "https://portal.test/go"), TestContext.CancellationToken);

        Assert.AreEqual(
            $"{Connector}v3/conversations/19%3A4a95f7d8db4c4e7fae857bcebe0623e6%40thread.tacv2%3Bmessageid%3D1730390400000/activities/1730390400000",
            teams.Requests[0].RequestUri!.AbsoluteUri);
        Assert.AreEqual("1730390400000", (string?)_sent[0]["id"]);
        Assert.Contains("Approved", _sent[0].ToJsonString());
    }

    // Why: each of these answers the same on every attempt; a day of retries would only delay the destination saying
    // what to do about it — and each fix is a different person's, so the reason has to name it.
    [TestMethod]
    [DataRow(ChannelId, HttpStatusCode.Forbidden, "BotNotInConversationRoster", "not in this channel's team")]
    [DataRow(PersonId, HttpStatusCode.Forbidden, "ForbiddenOperationException", "app setup policy installs it")]
    [DataRow(PersonId, HttpStatusCode.Forbidden, "MessageWritesBlocked", "blocked in this person's Teams")]
    [DataRow(ChannelId, HttpStatusCode.Unauthorized, "Unauthorized", "TeamsBot credential")]
    [DataRow(ChannelId, HttpStatusCode.RequestEntityTooLarge, "MessageSizeTooBig", "too large for Teams")]
    [DataRow(ChannelId, HttpStatusCode.BadRequest, "BadSyntax", "Teams refused it (400 BadSyntax): Not what it reads")]
    public async Task ARefusal_IsRecordedForGood_SayingWhatToDo(string to, HttpStatusCode status, string code, string says)
    {
        var teams = new DirectoryApi();
        On(teams, HttpMethod.Post, "/activities", () => Refusal(status, code, "Not what it reads."));
        On(teams, HttpMethod.Post, "/v3/conversations", () => to == PersonId && code == "MessageWritesBlocked"
            ? DirectoryApi.Json("""{"id": "a:1xYz"}""")
            : Refusal(status, code, "Not what it reads."));

        var message = TeamsMessages.Code("K7M2QX", "Platform");
        var refused = await Assert.ThrowsExactlyAsync<ApplicationFailureException>(() => to == PersonId
            ? Poster(teams).PostToPersonAsync(to, message, TestContext.CancellationToken)
            : Poster(teams).PostInChannelAsync(to, message, TestContext.CancellationToken));

        Assert.IsTrue(refused.NonRetryable);
        Assert.AreEqual(TeamsPoster.Refused, refused.ErrorType);
        Assert.Contains(says, refused.Message);
    }

    // Why: a post deleted in Teams is gone for good; the edit is a courtesy, and saying so beats a day of retrying it.
    [TestMethod]
    public async Task AnEditOfAPostThatIsGone_IsRefusedForGood()
    {
        var teams = On(new DirectoryApi(), HttpMethod.Put, "/activities/1", () => Refusal(HttpStatusCode.NotFound, "ActivityNotFound", "Gone."));

        var refused = await Assert.ThrowsExactlyAsync<ApplicationFailureException>(() => Poster(teams).UpdateAsync(
            new TeamsPost("a:1xYz", "1"), TeamsMessages.CodeSettled(forGroup: false, connected: true), TestContext.CancellationToken));

        Assert.IsTrue(refused.NonRetryable);
        Assert.Contains("no longer has the post", refused.Message);
    }

    // Why: a limit, a thread another post is writing to, and a Connector having a bad minute all clear on their own, so
    // they are retried rather than recorded as failed — after the wait Teams asks for, where it says one.
    [TestMethod]
    [DataRow(HttpStatusCode.TooManyRequests)]
    [DataRow(HttpStatusCode.PreconditionFailed)]
    [DataRow(HttpStatusCode.BadGateway)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task WhatClearsOnItsOwn_IsRetried_AfterTheWaitTeamsAsks(HttpStatusCode status)
    {
        var teams = On(new DirectoryApi(), HttpMethod.Post, "/v3/conversations", () => DirectoryApi.Status(status, ("Retry-After", "7")));

        var busy = await Assert.ThrowsExactlyAsync<ApplicationFailureException>(() => Poster(teams).PostInChannelAsync(
            ChannelId, TeamsMessages.Code("K7M2QX", "Platform"), TestContext.CancellationToken));

        Assert.IsFalse(busy.NonRetryable);
        Assert.AreEqual(TimeSpan.FromSeconds(7), busy.NextRetryDelay);
    }

    // Why: each token is minted from Entra by the broker; asking for one per post would cost a round trip to Microsoft
    // for every notification — and keeping one past its hour would have every post refused until the process restarts.
    [TestMethod]
    public async Task TheToken_IsKeptUntilShortlyBeforeItExpires()
    {
        var clock = new ManualClock();
        var expires = clock.Now.AddHours(1);
        var issued = 0;
        var tokens = new TeamsTokens(Broker(() => ++issued, expires), clock);

        var first = await tokens.TokenAsync(TestContext.CancellationToken);
        clock.Now = expires - TeamsTokens.Ahead - TimeSpan.FromSeconds(1);
        var second = await tokens.TokenAsync(TestContext.CancellationToken);
        clock.Now = expires - TeamsTokens.Ahead;
        var third = await tokens.TokenAsync(TestContext.CancellationToken);

        Assert.AreEqual(2, issued);
        Assert.AreSame(first, second);
        Assert.AreEqual("token-2", third.Token);
        Assert.AreEqual(Connector, third.Connector);
        Assert.DoesNotContain("token-2", third.ToString());
    }

    // Why: the activity holds the card alone — text beside it would be shown as a second message, which the edit, naming
    // the one id Teams answered with, would leave asking what was answered.
    [TestMethod]
    public void TheActivity_IsTheCardAlone_WithTheLineTheToastShows()
    {
        var activity = TeamsMessages.Notification(Delivery(), "https://portal.test/go").Activity();

        Assert.IsNull(activity["text"]);
        Assert.AreEqual("Plan approval: The plan for cart_service needs **approval**", (string?)activity["summary"]);
        Assert.HasCount(1, activity["attachments"]!.AsArray());
        Assert.AreEqual("1.5", (string?)activity["attachments"]![0]!["content"]!["version"]);
        Assert.AreEqual("Full", (string?)activity["attachments"]![0]!["content"]!["msteams"]!["width"]);
    }

    // Why: a text block reads markdown — "cart_service" would lose its underscore to italics and "**approval**" its
    // asterisks; the platform's text is shown as written, so none of it goes in one.
    [TestMethod]
    public void TheCard_ShowsThePlatformsTextAsWritten_AndFlagsWhatWaits()
    {
        var message = TeamsMessages.Notification(Delivery(), "https://portal.test/go");
        var card = Card(message).ToJsonString();

        Assert.DoesNotContain("\"TextBlock\"", card);
        Assert.Contains("The plan for cart_service needs **approval**", Texts(message));
        Assert.Contains("Planned & waiting [for] you", Texts(message));
        Assert.Contains("🟡  PLAN APPROVAL", Texts(message));
        Assert.AreEqual("warning", (string?)Box(message)["style"]);
        Assert.AreEqual("attention", (string?)Box(TeamsMessages.Notification(Delivery(severity: "Error"), "https://portal.test/go"))["style"]);
    }

    // Why: Action.Submit and Action.Execute call the bot, and Lembos takes no calls from Teams — a button that called
    // would fail where the reader can see it.
    [TestMethod]
    public void TheWayIn_OpensTheLink_AndCallsNothing()
    {
        var card = Card(TeamsMessages.Notification(Delivery(), "https://portal.test/go")).ToJsonString();

        Assert.Contains("\"type\":\"Action.OpenUrl\",\"title\":\"Open in Lembos\",\"url\":\"https://portal.test/go\"", card);
        Assert.DoesNotContain("Action.Submit", card);
        Assert.DoesNotContain("Action.Execute", card);
    }

    // Why: answered, the post must stop asking — a second person sent to approve what was approved is the failure.
    [TestMethod]
    public void AnAnsweredCard_SaysTheAnswer_AndStrikesWhatItAsked()
    {
        var message = TeamsMessages.Notification(Delivery("Approved", "Success"), "https://portal.test/go");
        var runs = Runs(Card(message));

        Assert.AreEqual("good", (string?)Box(message)["style"]);
        Assert.Contains("✅  PLAN APPROVAL", Texts(message));
        Assert.IsTrue(runs.Any(run => (string?)run["text"] == "Approved" && (string?)run["weight"] == "Bolder"));
        Assert.IsTrue(runs.Any(run => (string?)run["text"] == "Planned & waiting [for] you" && (bool?)run["strikethrough"] == true));
        Assert.DoesNotContain("🟡", Texts(message));
        Assert.AreEqual("The plan for cart_service needs **approval** — Approved", message.Summary);
    }

    // Why: a rejection marked with a tick, or tinted as a success, reads as approved to whoever scans the channel.
    [TestMethod]
    public void ARejection_IsMarkedAsOneEnding_NotWithTheTickAnApprovalGets()
    {
        var message = TeamsMessages.Notification(Delivery("Rejected: too risky", "Error"), "https://portal.test/go");

        Assert.AreEqual("attention", (string?)Box(message)["style"]);
        Assert.Contains("❌", Texts(message));
        Assert.DoesNotContain("✅", Texts(message));
    }

    // Why: a code still on show once entered reads as a channel waiting to be connected, and one replaced by a newer
    // code would be typed in and refused.
    [TestMethod]
    public void ASpentCode_IsReplacedBySayingWhatBecameOfIt()
    {
        var code = TeamsMessages.Code("K7M2QX", "Platform");
        var connected = TeamsMessages.CodeSettled(forGroup: true, connected: true);
        var replaced = TeamsMessages.CodeSettled(forGroup: false, connected: false);

        Assert.Contains("K7M2QX", Texts(code));
        Assert.AreEqual("accent", (string?)Box(code)["style"]);
        Assert.Contains("Connected", Texts(connected));
        Assert.AreEqual("good", (string?)Box(connected)["style"]);
        Assert.Contains("Code replaced", Texts(replaced));
        Assert.Contains("CONNECT YOUR TEAMS", Texts(replaced));
        Assert.AreEqual("default", (string?)Box(replaced)["style"]);
        Assert.DoesNotContain("K7M2QX", Texts(replaced));
    }


    /// <summary>The Orchestrator's broker, issuing <c>token-N</c> for the Nth token asked of it.</summary>
    private static IOrchestratorInternalClient Broker(Func<int> count, DateTimeOffset expires)
    {
        var mutation = Answering.Of<IIssueTeamsTokenMutation>((name, _) =>
        {
            if (name != nameof(IIssueTeamsTokenMutation.ExecuteAsync))
                return null;

            var data = new IssueTeamsTokenResult(new IssueTeamsToken_IssueChatCredential_CredentialAccessPayload(
                [],
                new IssueTeamsToken_IssueChatCredential_CredentialAccess_TeamsBotAccess(
                    Guid.CreateVersion7(), "teams-bot", $"token-{count()}", expires, Connector.TrimEnd('/'), AppId, TenantId)));

            return Task.FromResult(Answering.Of<IOperationResult<IIssueTeamsTokenResult>>((property, _) => property switch
            {
                "get_Data" => data,
                "get_Errors" => Array.Empty<IClientError>(),
                _ => null
            }));
        });

        return Answering.Of<IOrchestratorInternalClient>((name, _) => name == $"get_{nameof(IOrchestratorInternalClient.IssueTeamsToken)}" ? mutation : null);
    }

    /// <summary>Stands in for an interface, answering each call by its member's name.</summary>
    public class Answering : DispatchProxy
    {
        private Func<string, object?[]?, object?> _answer = null!;

        public static T Of<T>(Func<string, object?[]?, object?> answer) where T : class
        {
            var proxy = Create<T, Answering>();
            ((Answering)(object)proxy)._answer = answer;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => _answer(method!.Name, args);
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Clients(DirectoryApi teams) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => teams.Client();
    }

    private sealed class Tokens : ITeamsTokens
    {
        public Task<TeamsBot> TokenAsync(CancellationToken ct) =>
            Task.FromResult(new TeamsBot(AppId, TenantId, Connector, "teams-test", DateTimeOffset.MaxValue));
    }
}
