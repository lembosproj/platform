using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Infrastructure.Notifications;

/// <summary>Asks Slack, with the installation's app, whether a channel or person exists to post to (ADR019).</summary>
/// <remarks>
/// <c>conversations.info</c> answers for a private channel only once the app is in it, which is also when the app
/// could post there. So a channel it cannot see is refused as one it could not use.
/// </remarks>
internal sealed class SlackWorkspaceReader(
    ICredentialRepository credentials,
    ICredentialBroker broker,
    IHttpClientFactory clients) : ISlackWorkspaceReader
{
    public async Task<string> NameOfAsync(DestinationOwner owner, string id, CancellationToken ct = default)
    {
        var credential = await credentials.GetSlackAppAsync(ct)
                         ?? throw new OrchestratorDomainException("No Slack app is set up on this installation.");

        var token = await broker.IssueForNotificationsAsync(credential, ct) is TokenAccess slack
            ? slack.Token
            : throw new OrchestratorDomainException($"'{credential.Name}' is not a Slack app's token.");
        var client = clients.CreateClient(SlackApi.HttpClientName);

        var answer = owner == DestinationOwner.Person
            ? await SlackApi.CallAsync(client, token, "users.info", new Dictionary<string, string> { ["user"] = id }, ct)
            : await SlackApi.CallAsync(client, token, "conversations.info", new Dictionary<string, string> { ["channel"] = id }, ct);

        if (!SlackApi.IsOk(answer))
            throw new OrchestratorDomainException(Refusal(owner, id, SlackApi.Error(answer)));

        if (owner == DestinationOwner.Person)
        {
            var user = answer.GetProperty("user");

            if (user.TryGetProperty("deleted", out var deleted) && deleted.ValueKind is System.Text.Json.JsonValueKind.True)
                throw new OrchestratorDomainException($"Slack's member {id} is deactivated.");

            var profile = user.TryGetProperty("profile", out var found) ? found : user;
            return SlackApi.Text(profile, "real_name") is { Length: > 0 } real ? real
                : SlackApi.Text(user, "name") ?? id;
        }

        var channel = answer.GetProperty("channel");

        if (channel.TryGetProperty("is_archived", out var archived) && archived.ValueKind is System.Text.Json.JsonValueKind.True)
            throw new OrchestratorDomainException($"Slack's channel {id} is archived.");

        return SlackApi.Text(channel, "name") is { Length: > 0 } name ? $"#{name}" : id;
    }

    private static string Refusal(DestinationOwner owner, string id, string? error) => error switch
    {
        "channel_not_found" => $"Slack has no channel {id} that the Lembos app can see. A private channel has to invite the "
                               + "app first, with /invite and the app's name.",
        "user_not_found" => $"Slack has no member {id}. It is on the person's Slack profile, under ⋮, Copy member ID.",
        "missing_scope" => "The Lembos Slack app lacks a scope it needs to look this up: channels:read, groups:read and "
                           + "users:read.",
        { } refused when SlackApi.Refusals.Contains(refused) =>
            "Slack no longer accepts the Lembos app's token. The installation's Slack credential needs a new one.",
        _ => $"Slack could not say whether {(owner == DestinationOwner.Person ? "member" : "channel")} {id} is there: "
             + $"{error ?? "no answer"}."
    };
}
