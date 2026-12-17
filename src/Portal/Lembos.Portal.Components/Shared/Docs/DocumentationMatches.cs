using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Docs;

/// <summary>A search match's excerpt, cut into the parts that are its words and the parts between.</summary>
public static class DocumentationMatches
{
    /// <summary>
    /// The words a search looked for, as the Orchestrator reads them for a match's line: a phrase's words without its
    /// quotes, and neither a word to leave out (<c>-draft</c>) nor <c>or</c>.
    /// </summary>
    public static IReadOnlyList<string> TermsOf(string? text) =>
    [
        .. (text ?? string.Empty).Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Where(word => !word.StartsWith('-'))
            .Select(word => word.Trim('"', '\'', '(', ')', ',', '.', ';', ':', '!', '?'))
            .Where(word => word.Length > 0 && !word.Equals("or", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
    ];

    /// <summary>
    /// The excerpt in order, each part with whether it is a word searched for. Marks outside the excerpt, or
    /// overlapping one before, are left out rather than trusted.
    /// </summary>
    public static IEnumerable<(string Part, bool Marked)> Parts(
        string excerpt,
        IEnumerable<IDocumentationMatchMarkFields> marks)
    {
        var at = 0;

        foreach (var mark in marks.OrderBy(mark => mark.Start))
        {
            if (mark.Start < at || mark.Length <= 0 || mark.Start + mark.Length > excerpt.Length)
                continue;

            if (mark.Start > at)
                yield return (excerpt[at..mark.Start], false);

            yield return (excerpt.Substring(mark.Start, mark.Length), true);
            at = mark.Start + mark.Length;
        }

        if (at < excerpt.Length)
            yield return (excerpt[at..], false);
    }
}
