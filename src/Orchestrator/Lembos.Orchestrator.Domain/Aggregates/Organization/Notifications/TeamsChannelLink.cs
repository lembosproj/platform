using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;

/// <summary>
/// A Teams channel as its link names it: the channel's id, the team it is in (by the team's Microsoft 365 group), and
/// the tenant that both belong to (ADR019).
/// </summary>
/// <remarks>
/// The link rather than the ids, because Teams gives a person the link (⋯ beside the channel's name, Get link to
/// channel), and the channel's id is in its path and nowhere else they can see. A team's own link names no channel, so
/// it is refused rather than taken to mean the team's General channel.
/// </remarks>
/// <param name="TeamId">The team's id: its Microsoft 365 group's, a GUID.</param>
/// <param name="ChannelId">The channel's thread id, <c>19:…@thread.tacv2</c>.</param>
/// <param name="TenantId">The tenant the team is in, a GUID.</param>
public sealed record TeamsChannelLink(string TeamId, string ChannelId, string TenantId)
{
    /// <summary>
    /// The longest link accepted. It is longer than any address kept, because the link holds the channel's name,
    /// URL-encoded.
    /// </summary>
    public const int MaxLength = 2048;

    /// <summary>Where Teams' links point: its own host, and the one Microsoft 365 is moving it to.</summary>
    private static readonly string[] Hosts = ["teams.microsoft.com", "teams.cloud.microsoft"];

    public static TeamsChannelLink Parse(string link)
    {
        var given = link?.Trim() ?? string.Empty;

        if (given.Length > MaxLength
            || !Uri.TryCreate(given, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !Hosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)
            || uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) is not [var l, var channel, var id, ..]
            || !string.Equals(l, "l", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(channel, "channel", StringComparison.OrdinalIgnoreCase))
        {
            throw new OrchestratorDomainException(
                "That is not a Teams channel's link. In Teams, choose ⋯ beside the channel's name, then Get link to "
                + "channel, and paste what it copies.");
        }

        var query = Query(uri.Query);

        return new TeamsChannelLink(
            IdOf(query, "groupId", "the team it is in"),
            new TeamsChannelAddress(Uri.UnescapeDataString(id)).ChannelId,
            IdOf(query, "tenantId", "the tenant it is in"));
    }

    private static string IdOf(IReadOnlyDictionary<string, string> query, string parameter, string what) =>
        query.TryGetValue(parameter, out var value) && Guid.TryParse(value, out var id)
            ? id.ToString()
            : throw new OrchestratorDomainException(
                $"That Teams link does not say {what}. Copy the channel's link again: ⋯ beside its name, then Get link to "
                + "channel.");

    private static Dictionary<string, string> Query(string query) =>
        query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(pair => pair.Length == 2)
            .GroupBy(pair => Uri.UnescapeDataString(pair[0]), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(pairs => pairs.Key, pairs => Uri.UnescapeDataString(pairs.First()[1]), StringComparer.OrdinalIgnoreCase);
}
