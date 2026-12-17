using Lembos.Orchestrator.Application.Catalog.Docs;

namespace Lembos.Orchestrator.Infrastructure.Docs;

/// <summary>What a match is shown as: the line its words are in, and where in it they are.</summary>
internal static class DocumentationExcerpts
{
    /// <summary>How long an excerpt is, at most, around the first word found.</summary>
    internal const int MaxLength = 220;

    /// <summary>
    /// The words a search looks for, as the reader typed them: quotes taken off a phrase's words, and a word to leave
    /// out (<c>-draft</c>) left out of the words to find.
    /// </summary>
    public static IReadOnlyList<string> TermsOf(string text) =>
    [
        .. text.Split([' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Where(word => !word.StartsWith('-'))
            .Select(word => word.Trim('"', '\'', '(', ')', ',', '.', ';', ':', '!', '?'))
            .Where(word => word.Length > 0 && !word.Equals("or", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
    ];

    public static int Occurrences(string text, string term)
    {
        var count = 0;

        for (var at = text.IndexOf(term, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = text.IndexOf(term, at + term.Length, StringComparison.OrdinalIgnoreCase))
            count++;

        return count;
    }

    /// <summary>
    /// The first line that holds one of <paramref name="terms"/>, cut around it, with where each word is; or the
    /// section's first line, with no marks, where a word matched only by its stem.
    /// </summary>
    public static (string Excerpt, IReadOnlyList<DocumentationMatchMark> Marks) Of(string text, IReadOnlyList<string> terms)
    {
        var lines = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        var line = lines.FirstOrDefault(candidate =>
                       terms.Any(term => candidate.Contains(term, StringComparison.OrdinalIgnoreCase)))
                   ?? lines.FirstOrDefault()
                   ?? string.Empty;

        var first = terms
            .Select(term => line.IndexOf(term, StringComparison.OrdinalIgnoreCase))
            .Where(at => at >= 0)
            .DefaultIfEmpty(0)
            .Min();

        var start = line.Length <= MaxLength ? 0 : Math.Clamp(first - MaxLength / 3, 0, line.Length - MaxLength);
        var excerpt = line.Length <= MaxLength ? line : line.Substring(start, MaxLength);
        var lead = start > 0 ? "…" : string.Empty;
        var tail = start + excerpt.Length < line.Length ? "…" : string.Empty;
        var shown = lead + excerpt + tail;

        List<DocumentationMatchMark> marks = [];

        foreach (var term in terms)
        {
            for (var at = shown.IndexOf(term, StringComparison.OrdinalIgnoreCase); at >= 0;
                 at = shown.IndexOf(term, at + term.Length, StringComparison.OrdinalIgnoreCase))
                marks.Add(new DocumentationMatchMark(at, term.Length));
        }

        return (shown, [.. Merged(marks)]);
    }

    /// <summary>Marks in order, each overlapping pair made one, so no character is marked twice.</summary>
    private static IEnumerable<DocumentationMatchMark> Merged(List<DocumentationMatchMark> marks)
    {
        DocumentationMatchMark? open = null;

        foreach (var mark in marks.OrderBy(mark => mark.Start))
        {
            if (open is null)
            {
                open = mark;
                continue;
            }

            if (mark.Start <= open.Start + open.Length)
            {
                open = open with { Length = Math.Max(open.Length, mark.Start + mark.Length - open.Start) };
                continue;
            }

            yield return open;
            open = mark;
        }

        if (open is not null)
            yield return open;
    }
}
