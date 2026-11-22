namespace Lembos.Portal.Components.Shared;

/// <summary>
/// How the tool-version picker narrows a publisher's release list to what was typed.
/// </summary>
/// <remarks>
/// A prefix match comes first, then anything that contains the text. Somebody who types "1.9" wants the 1.9 line at
/// the top, not 1.19.0 or 0.1.9 because they happen to contain the digits. Within each group the newest comes first,
/// which is the order that the list arrives in.
/// </remarks>
public static class ToolReleases
{
    public static IEnumerable<string> Matching(IReadOnlyList<string>? releases, string? term)
    {
        if (releases is null || releases.Count == 0)
            return [];

        if (string.IsNullOrWhiteSpace(term))
            return releases;

        var typed = term.Trim().TrimStart('v', 'V');

        return releases
            .Where(release => release.StartsWith(typed, StringComparison.Ordinal))
            .Concat(releases.Where(release =>
                !release.StartsWith(typed, StringComparison.Ordinal)
                && release.Contains(typed, StringComparison.Ordinal)));
    }
}
