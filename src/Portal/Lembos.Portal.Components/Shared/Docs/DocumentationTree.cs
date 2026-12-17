using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Docs;

/// <summary>One page in the list of pages, under the name its folder leaves it.</summary>
/// <param name="Label">The page's title, without its folder's name where the title starts with it.</param>
public sealed record DocumentationTreePage(string Path, string Label);

/// <summary>
/// The pages as their folders hold them: a folder's own pages, then its folders, each a group of its own. The server
/// lists the pages in this order already (each folder's own page first), so this only groups them.
/// </summary>
/// <param name="Name">The folder's name as a reader reads it, <c>architecture-decisions</c> as "Architecture decisions";
/// empty for the documentation's own folder.</param>
/// <param name="Path">The folder's path in the documentation; empty for its own folder.</param>
public sealed record DocumentationTree(
    string Name,
    string Path,
    IReadOnlyList<DocumentationTreePage> Pages,
    IReadOnlyList<DocumentationTree> Folders)
{
    public static DocumentationTree Of(IEnumerable<IDocumentationPageItemFields> pages) =>
        Build(string.Empty, string.Empty, [.. pages.Select(page => (page.Path, page.Title))]);

    /// <summary>Whether the page at <paramref name="path"/> is in this folder or one inside it.</summary>
    public bool Holds(string? path) =>
        path is not null && (Path.Length == 0 || path.StartsWith(Path + "/", StringComparison.Ordinal));

    private static DocumentationTree Build(string name, string path, IReadOnlyList<(string Path, string Title)> pages)
    {
        var prefix = path.Length == 0 ? string.Empty : path + "/";

        List<DocumentationTreePage> own = [];
        List<string> folderOrder = [];
        Dictionary<string, List<(string, string)>> folders = new(StringComparer.Ordinal);

        foreach (var (pagePath, title) in pages)
        {
            var rest = pagePath[prefix.Length..];

            if (!rest.Contains('/'))
            {
                own.Add(new DocumentationTreePage(pagePath, Shorten(title, name)));
                continue;
            }

            var folder = rest[..rest.IndexOf('/')];

            if (!folders.TryGetValue(folder, out var held))
            {
                folders[folder] = held = [];
                folderOrder.Add(folder);
            }

            held.Add((pagePath, title));
        }

        return new DocumentationTree(
            name,
            path,
            own,
            [.. folderOrder.Select(folder => Build(Humanize(folder), prefix + folder, folders[folder]))]);
    }

    /// <summary>
    /// A title without the folder's name in front, which the group above it already says: "Automation — Behaviors" under
    /// "Automation" reads as "Behaviors".
    /// </summary>
    internal static string Shorten(string title, string folder)
    {
        if (folder.Length == 0)
            return title;

        foreach (var separator in new[] { " — ", " – ", " - ", ": " })
        {
            var lead = folder + separator;

            if (title.Length > lead.Length && title.StartsWith(lead, StringComparison.OrdinalIgnoreCase))
                return title[lead.Length..];
        }

        return title;
    }

    /// <summary>A folder's name as words: <c>architecture-decisions</c> reads "Architecture decisions".</summary>
    internal static string Humanize(string folder)
    {
        var words = folder.Replace('-', ' ').Replace('_', ' ').Trim();
        return words.Length == 0 ? folder : char.ToUpperInvariant(words[0]) + words[1..];
    }
}
