using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;

/// <summary>A message as Teams holds it: the conversation it is in, and its id there.</summary>
public sealed record TeamsPost(string ConversationId, string ActivityId) : ChatPost
{
    public override string In => ConversationId;

    public override string As => ActivityId;
}

/// <summary>Posts to Teams as the platform's bot, and edits what it posted (ADR019).</summary>
/// <remarks>
/// A person's post goes to their chat with the bot, which Teams opens or finds again, so a retried attempt never opens
/// a second chat.
/// </remarks>
internal sealed class TeamsPoster(IHttpClientFactory clients, ITeamsTokens tokens)
{
    internal const string HttpClientName = "teams";

    /// <summary>The error type of a post no attempt will make.</summary>
    public const string Refused = "TeamsRefused";

    /// <summary>
    /// The call a refusal answered, which decides what it means: a 403 needs one fix in a channel, another in a chat.
    /// </summary>
    internal enum Step { Thread, Chat, Edit }

    /// <summary>Starts a thread in a channel.</summary>
    /// <param name="channelId">The channel's <c>19:…@thread.tacv2</c> id.</param>
    public async Task<TeamsPost> PostInChannelAsync(string channelId, TeamsMessage message, CancellationToken ct)
    {
        var bot = await tokens.TokenAsync(ct);
        var answer = await CallAsync(bot, HttpMethod.Post, "v3/conversations", new JsonObject
        {
            ["isGroup"] = true,
            ["bot"] = new JsonObject { ["id"] = bot.AppId },
            ["channelData"] = new JsonObject
            {
                ["channel"] = new JsonObject { ["id"] = channelId },
                ["tenant"] = new JsonObject { ["id"] = bot.TenantId }
            },
            ["activity"] = message.Activity(),
            ["tenantId"] = bot.TenantId
        }, Step.Thread, ct);

        return new TeamsPost(answer.GetProperty("id").GetString()!, answer.GetProperty("activityId").GetString()!);
    }

    /// <summary>Writes in a person's chat with the bot.</summary>
    /// <param name="objectId">Their Microsoft Entra object id.</param>
    public async Task<TeamsPost> PostToPersonAsync(string objectId, TeamsMessage message, CancellationToken ct)
    {
        var bot = await tokens.TokenAsync(ct);
        var chat = await CallAsync(bot, HttpMethod.Post, "v3/conversations", new JsonObject
        {
            ["bot"] = new JsonObject { ["id"] = bot.AppId },
            ["members"] = new JsonArray { new JsonObject { ["id"] = objectId } },
            ["channelData"] = new JsonObject { ["tenant"] = new JsonObject { ["id"] = bot.TenantId } },
            ["tenantId"] = bot.TenantId
        }, Step.Chat, ct);

        var conversationId = chat.GetProperty("id").GetString()!;
        var sent = await CallAsync(bot, HttpMethod.Post,
            $"v3/conversations/{Uri.EscapeDataString(conversationId)}/activities", message.Activity(), Step.Chat, ct);

        return new TeamsPost(conversationId, sent.GetProperty("id").GetString()!);
    }

    public async Task UpdateAsync(TeamsPost post, TeamsMessage message, CancellationToken ct)
    {
        var bot = await tokens.TokenAsync(ct);
        var activity = message.Activity();
        activity["id"] = post.ActivityId;

        await CallAsync(bot, HttpMethod.Put,
            $"v3/conversations/{Uri.EscapeDataString(post.ConversationId)}/activities/{Uri.EscapeDataString(post.ActivityId)}",
            activity, Step.Edit, ct);
    }

    private async Task<JsonElement> CallAsync(
        TeamsBot bot, HttpMethod method, string path, JsonObject body, Step step, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, $"{bot.Connector}{path}")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bot.Token);

        using var response = await clients.CreateClient(HttpClientName).SendAsync(request, ct);
        var answer = await response.Content.ReadAsStringAsync(ct);

        if (response.IsSuccessStatusCode)
        {
            if (answer.Length == 0)
                return default;

            using var document = JsonDocument.Parse(answer);
            return document.RootElement.Clone();
        }

        var (code, said) = ErrorOf(answer);

        // What clears on its own: a limit, a thread another post is writing to at the same moment, a Connector having a
        // bad minute. Retried after the wait Teams asks for when it names one, on Temporal's backoff when it does not.
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.PreconditionFailed
            or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
        {
            var wait = RetryAfter(response);
            throw new ApplicationFailureException(
                $"Teams answered {(int)response.StatusCode} {code ?? response.StatusCode.ToString()}; retried"
                + (wait is { } after ? $" after {after}." : "."),
                nextRetryDelay: wait);
        }

        throw new ApplicationFailureException(
            Explain(response.StatusCode, code, said, step), errorType: Refused, nonRetryable: true);
    }

    /// <summary>What a refusal means to the reader of the destination's page, and what to do, if anything.</summary>
    internal static string Explain(HttpStatusCode status, string? code, string? message, Step step) => (status, code, step) switch
    {
        (HttpStatusCode.Unauthorized, _, _) =>
            "Teams refused the Lembos bot's token. Check the installation's TeamsBot credential: the app id its Azure Bot is "
            + "registered with, its tenant, and its secret.",
        (_, "MessageWritesBlocked", _) =>
            "The Lembos app is blocked in this person's Teams: nothing reaches them there until they unblock it.",
        (HttpStatusCode.Forbidden, "BotNotInConversationRoster", _) =>
            "The Lembos app is not in this channel's team: a team owner adds it to the team, from Apps in Teams.",
        (HttpStatusCode.Forbidden, _, Step.Chat) =>
            "The Lembos app is not installed in this person's Teams: the Teams admin's app setup policy installs it, or "
            + "they add it themselves, from Apps in Teams.",
        (HttpStatusCode.NotFound, _, Step.Edit) => "Teams no longer has the post to update.",
        (HttpStatusCode.RequestEntityTooLarge, _, _) => "The message is too large for Teams.",
        _ => $"Teams refused it ({(int)status} {code ?? status.ToString()})"
             + (message is { Length: > 0 } ? $": {message.TrimEnd('.')}." : ".")
    };

    /// <remarks>A gateway in front of the Connector may answer with anything.</remarks>
    private static (string? Code, string? Message) ErrorOf(string answer)
    {
        try
        {
            using var document = JsonDocument.Parse(answer);

            return document.RootElement is { ValueKind: JsonValueKind.Object } root
                   && root.TryGetProperty("error", out var error) && error.ValueKind is JsonValueKind.Object
                ? (TextOf(error, "code"), TextOf(error, "message"))
                : (null, null);
        }
        catch (JsonException)
        {
            return (null, null);
        }

        static string? TextOf(JsonElement error, string name) =>
            error.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response) => response.Headers.RetryAfter switch
    {
        { Delta: { } delta } when delta > TimeSpan.Zero => delta,
        { Date: { } date } when date > DateTimeOffset.UtcNow => date - DateTimeOffset.UtcNow,
        _ => null
    };
}

/// <param name="Connector">The Connector's service URL, ending in a slash.</param>
internal sealed record TeamsBot(string AppId, string TenantId, string Connector, string Token, DateTimeOffset ExpiresAt)
{
    // A record prints every member, and the token is not one to print.
    public override string ToString() => $"Teams bot {AppId} in {TenantId}";
}

/// <summary>The Teams bot and a Connector token for it, from the Orchestrator's broker (ADR018).</summary>
internal interface ITeamsTokens
{
    /// <exception cref="ApplicationFailureException">No Teams bot is named for notifications.</exception>
    Task<TeamsBot> TokenAsync(CancellationToken ct);
}

/// <remarks>
/// Kept for the process until shortly before it expires, because the broker mints each token from Entra. It is held
/// only in memory, so it is never in a log or a workflow's history.
/// </remarks>
internal sealed class TeamsTokens(IOrchestratorInternalClient orchestrator, TimeProvider clock) : ITeamsTokens
{
    /// <summary>How long before it expires a token is given up, so none expires on its way to Teams.</summary>
    internal static readonly TimeSpan Ahead = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _issuing = new(1, 1);
    private TeamsBot? _bot;

    public async Task<TeamsBot> TokenAsync(CancellationToken ct)
    {
        if (Fresh(_bot) is { } bot)
            return bot;

        // One at a time, so a burst of posts as the token runs out asks the broker once rather than once each.
        await _issuing.WaitAsync(ct);

        try
        {
            return Fresh(_bot) ?? (_bot = await IssueAsync(ct));
        }
        finally
        {
            _issuing.Release();
        }
    }

    private TeamsBot? Fresh(TeamsBot? bot) => bot is not null && clock.GetUtcNow() < bot.ExpiresAt - Ahead ? bot : null;

    private async Task<TeamsBot> IssueAsync(CancellationToken ct)
    {
        var issued = await orchestrator.IssueTeamsToken.ExecuteAsync(ct);

        // Refused by the Orchestrator — no Teams bot named, Entra refusing its secret — is the deployment's to fix;
        // retrying finds the same.
        if (issued.Refusals(data => data.IssueChatCredential) is { Count: > 0 } errors)
            throw new ApplicationFailureException(errors[0].Message, errorType: TeamsPoster.Refused, nonRetryable: true);

        return issued.Data?.IssueChatCredential.CredentialAccess is ITeamsBotAccessFields
        {
            Token.Length: > 0, AppId.Length: > 0, TenantId.Length: > 0, ConnectorUrl.Length: > 0
        } bot
            ? new TeamsBot(
                bot.AppId, bot.TenantId, bot.ConnectorUrl.EndsWith('/') ? bot.ConnectorUrl : $"{bot.ConnectorUrl}/",
                bot.Token, bot.ExpiresAt)
            : throw new ApplicationFailureException(
                "The broker issued no Teams token, or not the bot it is for.", errorType: TeamsPoster.Refused, nonRetryable: true);
    }
}
