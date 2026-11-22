using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Lembos.Orchestrator.Application.Infrastructure.Credentials;
using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Infrastructure.Security;

namespace Lembos.Orchestrator.Infrastructure.Notifications;

/// <summary>
/// Asks Microsoft, with the installation's Teams bot, whether a person or a channel exists to post to (ADR019).
/// </summary>
/// <remarks>
/// Graph is asked for a person, because only Graph knows somebody by their email. For a channel, Graph is asked for its
/// team's General channel, whose id is the team's own id at the Bot Connector, because a link names a team only by its
/// Microsoft 365 group. Then the Connector is asked, and it answers for a team only once the bot is added to it. A post
/// asks the same question, so a team the bot could not post in is refused here, not later as a code that never
/// arrives. It takes the concrete broker, not its port, because only this assembly uses the Graph token.
/// </remarks>
internal sealed class TeamsDirectoryReader(
    ICredentialRepository credentials,
    CredentialBroker broker,
    IHttpClientFactory clients) : ITeamsDirectoryReader
{
    public async Task<TeamsPerson> PersonAsync(string email, CancellationToken ct = default)
    {
        var (credential, _) = await BotAsync(ct);
        var token = await broker.IssueTeamsGraphTokenAsync(credential, ct);
        var client = clients.CreateClient(TeamsApi.GraphClientName);

        string Refused(HttpStatusCode status, string error) => status switch
        {
            HttpStatusCode.Forbidden =>
                "The Teams bot's app may not look people up: grant it Microsoft Graph's User.Read.All application "
                + "permission, and an administrator's consent.",
            HttpStatusCode.Unauthorized => $"Microsoft Graph refused the Teams bot's token: {error}",
            _ => $"Microsoft Entra could not say who {email} is: {(int)status} {error}"
        };

        // By the name they sign in with first, which is usually their address; then by their address, for an
        // organisation whose sign-in names are not.
        var found = await GetAsync(
            client, token, $"{TeamsApi.GraphUrl}/users/{Uri.EscapeDataString(email)}?$select=id,displayName", Refused, ct);

        if (found is null)
        {
            var filter = Uri.EscapeDataString($"mail eq '{email.Replace("'", "''", StringComparison.Ordinal)}'");
            var listed = await GetAsync(
                client, token, $"{TeamsApi.GraphUrl}/users?$filter={filter}&$select=id,displayName", Refused, ct);

            found = listed is { } answer && answer.TryGetProperty("value", out var people)
                    && people.ValueKind == JsonValueKind.Array && people.GetArrayLength() > 0
                ? people[0]
                : null;
        }

        if (found is not { } person || TeamsApi.Text(person, "id") is not { Length: > 0 } objectId)
            throw new OrchestratorDomainException($"Microsoft Entra has nobody with the address {email}.");

        return new TeamsPerson(objectId, TeamsApi.Text(person, "displayName") is { Length: > 0 } name ? name : email);
    }

    public async Task<string> ChannelAsync(TeamsChannelLink link, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(link);

        var (credential, bot) = await BotAsync(ct);

        if (!string.Equals(link.TenantId, bot.TenantId, StringComparison.OrdinalIgnoreCase))
        {
            throw new OrchestratorDomainException(
                "That channel is in another organisation's Teams: the Lembos bot posts only in its own organisation's.");
        }

        var general = await GetAsync(
            clients.CreateClient(TeamsApi.GraphClientName), await broker.IssueTeamsGraphTokenAsync(credential, ct),
            $"{TeamsApi.GraphUrl}/teams/{Uri.EscapeDataString(link.TeamId)}/primaryChannel?$select=id",
            (status, error) => status switch
            {
                HttpStatusCode.Forbidden =>
                    "The Teams bot's app may not read a team's channels: grant it Microsoft Graph's Channel.ReadBasic.All "
                    + "application permission, and an administrator's consent.",
                HttpStatusCode.Unauthorized => $"Microsoft Graph refused the Teams bot's token: {error}",
                _ => $"Microsoft Teams could not say which team that link is in: {(int)status} {error}"
            },
            ct);

        if (general is null || TeamsApi.Text(general.Value, "id") is not { Length: > 0 } teamId)
        {
            throw new OrchestratorDomainException(
                "Microsoft Teams has no team for that link: it may have been deleted. Copy the channel's link again.");
        }

        var connector = clients.CreateClient(TeamsApi.ConnectorClientName);
        var token = await broker.IssueForNotificationsAsync(credential, ct) is TeamsBotAccess issued
            ? issued.Token
            : throw new OrchestratorDomainException($"'{credential.Name}' is not a Teams bot.");
        var teamUrl = $"{TeamsBotIdentity.ServiceUrl}v3/teams/{Uri.EscapeDataString(teamId)}";

        const string notInTeam = "Add the Lembos app to the team first: it is not in the team that channel is in.";

        string Refused(HttpStatusCode status, string error) => status switch
        {
            HttpStatusCode.Forbidden or HttpStatusCode.NotFound => notInTeam,
            HttpStatusCode.Unauthorized => $"The Bot Connector refused the Teams bot's token: {error}",
            _ => $"Microsoft Teams could not say whether the Lembos app is in that team: {(int)status} {error}"
        };

        var team = await GetAsync(connector, token, teamUrl, Refused, ct)
                   ?? throw new OrchestratorDomainException(notInTeam);
        var teamName = TeamsApi.Text(team, "name") is { Length: > 0 } named ? named : null;

        var conversations = await GetAsync(connector, token, $"{teamUrl}/conversations", Refused, ct)
                            ?? throw new OrchestratorDomainException(notInTeam);

        // The Connector lists the channels a bot can post in, so one it leaves out is private — or not this team's.
        var channel = conversations.TryGetProperty("conversations", out var listed) && listed.ValueKind == JsonValueKind.Array
            ? listed.EnumerateArray()
                .Where(each => string.Equals(TeamsApi.Text(each, "id"), link.ChannelId, StringComparison.OrdinalIgnoreCase))
                .Select(each => (JsonElement?)each)
                .FirstOrDefault()
            : null;

        if (channel is not { } found)
        {
            throw new OrchestratorDomainException(
                $"That channel is not in {teamName ?? "that team"}, or is private: bots cannot post in private channels.");
        }

        // General is the one channel the Connector names nothing: its id is the team's own.
        return $"{teamName ?? "Teams"} › {(TeamsApi.Text(found, "name") is { Length: > 0 } name ? name : "General")}";
    }

    private async Task<(Credential Credential, TeamsBotIdentity Bot)> BotAsync(CancellationToken ct) =>
        await credentials.GetTeamsBotAsync(ct) is { Identity: TeamsBotIdentity bot } credential
            ? (credential, bot)
            : throw new OrchestratorDomainException("No Teams bot is set up on this installation.");

    /// <summary>One GET: its answer, null for a 404, or <paramref name="refused"/>'s refusal otherwise.</summary>
    private static async Task<JsonElement?> GetAsync(
        HttpClient client,
        string token,
        string url,
        Func<HttpStatusCode, string, string> refused,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        HttpResponseMessage response;

        try
        {
            response = await client.SendAsync(request, ct);
        }
        catch (Exception unanswered) when (unanswered is HttpRequestException
                                               || (unanswered is TaskCanceledException && !ct.IsCancellationRequested))
        {
            throw new OrchestratorDomainException($"Microsoft did not answer: {unanswered.Message}");
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;

            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
                throw new OrchestratorDomainException(refused(response.StatusCode, TeamsApi.Error(body)));

            using var answer = JsonDocument.Parse(body);
            return answer.RootElement.Clone();
        }
    }
}
