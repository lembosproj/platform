namespace Lembos.Portal.Components.Shared;

/// <summary>
/// What a run's halves are called on screen.
/// </summary>
/// <remarks>
/// <b>The stage key is data and its heading is not.</b> An executor declares which half a phase belongs to, because
/// only the executor knows. Terraform's runs have two halves, and a tool that deploys straight through has one. The
/// name a reader sees for a half is display text, and display text belongs in the Portal, not in a column. If "What
/// would change" were stored in Postgres, changing a heading would need a migration, and two executors could word the
/// same stage differently.
/// <para>
/// A stage that this class does not know still renders, under its own key written as a heading. A heading that reads
/// <c>Rollout</c> instead of a phrase somebody would have written is a small loss. A phase that does not appear,
/// because nobody registered its stage here, is output that a reader cannot get to.
/// </para>
/// </remarks>
public static class RunStageVocabulary
{
    /// <summary>Working out what would change.</summary>
    public const string Plan = "plan";

    /// <summary>Making the changes, and reporting what exists afterwards.</summary>
    public const string Apply = "apply";

    /// <summary>Whether two stage keys name the same half, however each was spelled.</summary>
    public static bool Is(string? stage, string expected) =>
        string.Equals(stage, expected, StringComparison.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> Headings = new(StringComparer.OrdinalIgnoreCase)
    {
        [Plan] = "What would change",
        [Apply] = "What changed"
    };

    /// <summary>
    /// What to head a stage with, falling back to the key itself where nothing better is registered.
    /// </summary>
    public static string HeadingFor(string? stage)
    {
        if (stage is not { Length: > 0 } key)
            return string.Empty;

        return Headings.TryGetValue(key, out var heading) ? heading : TitleCase(key);
    }

    /// <summary>
    /// A key as a reader would write it: <c>helm-upgrade</c> becomes <c>Helm upgrade</c>.
    /// </summary>
    /// <remarks>
    /// Separators become spaces and only the first word is capitalised, because that is how the registered headings
    /// read. A fallback in Title Case would look like a different kind of thing from the stages beside it.
    /// </remarks>
    internal static string TitleCase(string key)
    {
        var words = key.Replace('-', ' ').Replace('_', ' ').Trim();

        return words.Length == 0 ? string.Empty : char.ToUpperInvariant(words[0]) + words[1..];
    }
}
