using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;

/// <summary>A message as Slack holds it: the conversation it is in, and its timestamp, which is its id there.</summary>
public sealed record SlackPost(string Channel, string Ts) : ChatPost
{
    public override string In => Channel;

    public override string As => Ts;
}

/// <summary>Posts to Slack as the platform's app, and edits what it posted (ADR019).</summary>
/// <remarks>Slack answers a refusal with 200 and <c>"ok": false</c>.</remarks>
internal sealed class SlackPoster(IHttpClientFactory clients, ISlackTokens tokens)
{
    internal const string HttpClientName = "slack";

    /// <summary>The error type of a post no attempt will make.</summary>
    public const string Refused = "SlackRefused";

    /// <param name="channel">A channel's id, or a member's, which Slack posts to as a direct message.</param>
    public async Task<SlackPost> PostAsync(string channel, SlackMessage message, CancellationToken ct)
    {
        var body = Body(message);
        body["channel"] = channel;
        body["unfurl_links"] = false;
        body["unfurl_media"] = false;

        var answer = await CallAsync("chat.postMessage", body, ct);

        return new SlackPost(answer.GetProperty("channel").GetString()!, answer.GetProperty("ts").GetString()!);
    }

    public async Task UpdateAsync(SlackPost post, SlackMessage message, CancellationToken ct)
    {
        var body = Body(message);
        body["channel"] = post.Channel;
        body["ts"] = post.Ts;

        await CallAsync("chat.update", body, ct);
    }

    /// <remarks>An update without attachments would keep the old ones, so the field is always sent.</remarks>
    private static JsonObject Body(SlackMessage message) => new()
    {
        ["text"] = message.Text,
        ["blocks"] = message.Blocks,
        ["attachments"] = message.Attachments ?? []
    };

    private async Task<JsonElement> CallAsync(string method, JsonObject body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://slack.com/api/{method}")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.TokenAsync(ct));

        using var response = await clients.CreateClient(HttpClientName).SendAsync(request, ct);

        // A rate limit is the one refusal that clears on its own: left to Temporal's backoff, which waits longer each time.
        if (response.StatusCode is HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException($"Slack is limiting {method}; retried after {response.Headers.RetryAfter}.");

        response.EnsureSuccessStatusCode();

        using var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = answer.RootElement.Clone();

        if (root.TryGetProperty("ok", out var ok) && ok.ValueKind is JsonValueKind.True)
            return root;

        var error = root.TryGetProperty("error", out var named) ? named.GetString() ?? "unknown" : "unknown";

        throw error is "ratelimited" or "internal_error" or "fatal_error" or "service_unavailable" or "request_timeout"
            ? new InvalidOperationException($"Slack could not {method}: {error}.")
            : new ApplicationFailureException(Explain(error), errorType: Refused, nonRetryable: true);
    }

    /// <summary>What a refusal means to the reader of the destination's page, and what to do, if anything.</summary>
    internal static string Explain(string error) => error switch
    {
        "not_in_channel" => "The Lembos app is not in this channel: invite it, with /invite @ and the app's name.",
        "channel_not_found" => "Slack has no such channel that the Lembos app can see. A private one has to invite the app first.",
        "is_archived" => "The channel is archived.",
        "user_not_found" or "cannot_dm_bot" => "Slack has no such person to message.",
        "user_disabled" or "account_inactive" => "That Slack account is deactivated.",
        "invalid_auth" or "not_authed" or "token_revoked" or "token_expired" =>
            "Slack no longer accepts the Lembos app's token. The installation's Slack credential needs a new one.",
        "missing_scope" => "The Lembos app lacks a scope it needs: chat:write, and channels:read, groups:read and users:read.",
        "message_not_found" or "cant_update_message" => "Slack no longer has the message to update.",
        _ => $"Slack refused it: {error}."
    };
}

/// <summary>The Slack app's bot token, from the Orchestrator's broker, for one call (ADR018).</summary>
internal interface ISlackTokens
{
    /// <exception cref="ApplicationFailureException">No Slack app is named for notifications.</exception>
    Task<string> TokenAsync(CancellationToken ct);
}

internal sealed class SlackTokens(IOrchestratorInternalClient orchestrator) : ISlackTokens
{
    public async Task<string> TokenAsync(CancellationToken ct)
    {
        var issued = await orchestrator.IssueSlackToken.ExecuteAsync(ct);

        // Refused by the Orchestrator — no Slack credential named — is the deployment's to fix; retrying finds the same.
        if (issued.Refusals(data => data.IssueChatCredential) is { Count: > 0 } errors)
            throw new ApplicationFailureException(errors[0].Message, errorType: SlackPoster.Refused, nonRetryable: true);

        return issued.Data?.IssueChatCredential.CredentialAccess is ITokenAccessFields { Token.Length: > 0 } slack
            ? slack.Token
            : throw new ApplicationFailureException("The broker issued no Slack token.", errorType: SlackPoster.Refused, nonRetryable: true);
    }
}
