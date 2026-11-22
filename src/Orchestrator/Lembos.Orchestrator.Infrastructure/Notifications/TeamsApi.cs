using System.Text.Json;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Infrastructure.Security;

namespace Lembos.Orchestrator.Infrastructure.Notifications;

/// <summary>
/// The Teams APIs the Orchestrator calls, and what the bot's app must be granted for Graph to answer. The Bot Connector
/// is asked for a team and its channels. Microsoft Graph is asked for a person, and for a team's id at the Connector.
/// </summary>
internal static class TeamsApi
{
    public const string ConnectorClientName = "teams";

    public const string GraphClientName = "graph";

    public const string GraphUrl = "https://graph.microsoft.com/v1.0";

    /// <summary>
    /// The Graph application permissions the bot's app needs, each with the wider ones that also grant it. They find a
    /// person by their email, and a team's General channel (the team's own id at the Connector) from a channel's link.
    /// </summary>
    public static readonly IReadOnlyList<(string Permission, IReadOnlyList<string> Wider)> GraphPermissions =
    [
        ("User.Read.All", ["User.ReadWrite.All", "Directory.Read.All", "Directory.ReadWrite.All"]),
        ("Channel.ReadBasic.All", ["ChannelSettings.Read.All", "ChannelSettings.ReadWrite.All"])
    ];

    /// <summary>The bot, as a refusal names it.</summary>
    public static string Bot(TeamsBotIdentity bot) => $"the Teams bot {bot.AppId}";

    /// <summary>What <paramref name="roles"/> lacks, by the names an administrator grants.</summary>
    public static IReadOnlyList<string> MissingPermissions(IReadOnlySet<string> roles) =>
    [
        .. GraphPermissions
            .Where(needed => !roles.Contains(needed.Permission) && !needed.Wider.Any(roles.Contains))
            .Select(needed => needed.Permission)
    ];

    /// <summary>
    /// The application permissions a token was issued with (<see cref="EntraClaims"/>). They are read only to tell a
    /// check what to grant.
    /// </summary>
    public static IReadOnlySet<string> Roles(string token) =>
        EntraClaims.Read<IReadOnlySet<string>>(token, payload =>
            payload.TryGetProperty("roles", out var roles) && roles.ValueKind == JsonValueKind.Array
                ? roles.EnumerateArray().Select(role => role.GetString()).OfType<string>().ToHashSet(StringComparer.Ordinal)
                : null)
        ?? new HashSet<string>();

    /// <summary>
    /// What Graph or the Connector says failed: the error's code and message, or the start of the body.
    /// </summary>
    public static string Error(string body)
    {
        try
        {
            var error = JsonDocument.Parse(body).RootElement.GetProperty("error");
            var code = error.TryGetProperty("code", out var named) ? named.GetString() : null;
            var message = error.TryGetProperty("message", out var said) ? said.GetString() : null;

            return string.Join(": ", new[] { code, message }.Where(part => !string.IsNullOrWhiteSpace(part)));
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return body.Length > 200 ? body[..200] : body;
        }
    }

    public static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind is JsonValueKind.String ? value.GetString() : null;
}
