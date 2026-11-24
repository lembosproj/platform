namespace Lembos.Portal.Components.Shared;

/// <summary>Whether a title under a tab says what the tab says already.</summary>
public static class TabTitles
{
    /// <summary>
    /// True when the tab's label stands in the title as whole words: "Audit trail" under Audit, "Effective permissions"
    /// under Permissions. "Depends on" under Dependencies says more than its tab, and is kept.
    /// </summary>
    public static bool Repeats(string? tab, string? title)
    {
        if (string.IsNullOrWhiteSpace(tab) || string.IsNullOrWhiteSpace(title))
            return false;

        var tabWords = Words(tab);
        var titleWords = Words(title);

        for (var start = 0; start + tabWords.Length <= titleWords.Length; start++)
        {
            if (tabWords.Select((word, offset) => titleWords[start + offset] == word).All(same => same))
                return true;
        }

        return false;
    }

    private static string[] Words(string text) =>
        text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
