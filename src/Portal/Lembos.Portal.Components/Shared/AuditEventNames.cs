using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared;

/// <summary>
/// The Event filter of an audit trail and of the audit log: the names set, as the address keeps them, and the
/// choices, as the server counted them.
/// </summary>
/// <remarks>
/// One address key with the names joined by commas, so a link names the whole set. An event name is kebab-case and
/// holds no comma.
/// </remarks>
public static class AuditEventNames
{
    public static IReadOnlyList<string> Parse(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct()];

    /// <summary>The names as the address keeps them; null for none, so the key leaves the address.</summary>
    public static string? Format(IReadOnlyList<string> names) => names.Count == 0 ? null : string.Join(',', names);

    /// <summary>Each event in the reader's words, with how many entries it has.</summary>
    public static IReadOnlyList<(string Value, string Text)> Options(
        IEnumerable<IListAuditEventCounts_AuditEventCounts> counts) =>
        [
            .. counts
                .Select(count => (count.EventName, $"{AuditEventName.Humanise(count.EventName)} ({count.Count})"))
                .OrderBy(option => option.Item2, StringComparer.OrdinalIgnoreCase)
        ];
}
