using System.Text.RegularExpressions;

namespace Lembos.Platform.Worker.Workflows.Documentation;

/// <summary>One file a read found in the folder: a Markdown page, or an image a page may show.</summary>
/// <param name="Index">Where it is kept in the snapshot, numbered by path from zero.</param>
/// <param name="Path">Its path in the folder, with forward slashes.</param>
/// <param name="Title">A page's first heading, or its file name where it has none; null for an image.</param>
internal sealed record DocumentationFileFound(int Index, string Path, string FullPath, string? Title, long Bytes);

/// <summary>The limits a folder is read up to, as the Orchestrator sets them.</summary>
internal sealed record DocumentationReadLimits(int MaxPages, long MaxPageBytes, long MaxImageBytes, long MaxSnapshotBytes);

/// <summary>What a checked-out documentation folder holds, within the limits, and nothing else of the repository.</summary>
/// <remarks>
/// <para>
/// <b>A link is never followed.</b> A symbolic link in a repository can point anywhere on the machine that checks it
/// out, so a link, to a file or a folder, is left out as if it were not there.
/// </para>
/// <para>
/// <b>A folder over a limit is not read at all</b>, and the reason names the limit, so the documentation is never half
/// shown. The Orchestrator holds a snapshot to the same limits.
/// </para>
/// </remarks>
internal static partial class DocumentationFolder
{
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp"];

    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive
    };

    /// <summary>The folder's pages and images, numbered by path; or why the folder is not read.</summary>
    public static (IReadOnlyList<DocumentationFileFound> Files, string? Refused) Read(
        string folder,
        string folderName,
        DocumentationReadLimits limits)
    {
        if (!Directory.Exists(folder) || IsLink(folder))
            return ([], $"{Describe(folderName)} is not a folder in the repository.");

        var root = Path.GetFullPath(folder);

        var paths = Directory.EnumerateFiles(root, "*", Walk)
            .Where(path => !IsUnderGit(root, path) && !IsLinked(root, path))
            .Where(path => IsPage(path) || IsImage(path))
            .Select(path => (Full: path, Relative: Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/')))
            .OrderBy(path => path.Relative, StringComparer.Ordinal)
            .ToList();

        var pages = paths.Count(path => IsPage(path.Full));

        if (pages == 0)
            return ([], $"{Describe(folderName)} has no Markdown page.");

        if (pages > limits.MaxPages)
            return ([], $"The folder has {pages} pages, and at most {limits.MaxPages} are read.");

        List<DocumentationFileFound> files = [];
        long total = 0;

        foreach (var (full, relative) in paths)
        {
            var bytes = new FileInfo(full).Length;
            var page = IsPage(full);

            if (page && bytes > limits.MaxPageBytes)
                return ([], $"The page {relative} is {Size(bytes)}, and a page is read up to {Size(limits.MaxPageBytes)}.");

            if (!page && bytes > limits.MaxImageBytes)
                return ([], $"The image {relative} is {Size(bytes)}, and an image is read up to {Size(limits.MaxImageBytes)}.");

            total += bytes;

            if (total > limits.MaxSnapshotBytes)
                return ([], $"The folder's pages and images are more than {Size(limits.MaxSnapshotBytes)}, which a folder is read up to.");

            files.Add(new DocumentationFileFound(files.Count, relative, full, page ? TitleOf(full) : null, bytes));
        }

        return (files, null);
    }

    /// <summary>
    /// A page's title: its front matter's <c>title</c>, where it has one, as a site generator would show it; or else its
    /// first heading, outside fenced code; or else its file name. The list shows it, so it is cut to one short line.
    /// </summary>
    /// <remarks>
    /// Front matter first, because a page that names its title there usually starts with its first section, and a list
    /// of pages titled "Context" says nothing.
    /// </remarks>
    internal static string TitleOf(string path)
    {
        var fenced = false;
        string? previous = null;
        var lineNumber = 0;
        var frontMatter = false;

        foreach (var line in File.ReadLines(path))
        {
            lineNumber++;
            var trimmed = line.Trim();

            if (lineNumber == 1 && trimmed == "---")
            {
                frontMatter = true;
                continue;
            }

            if (frontMatter)
            {
                if (trimmed is "---" or "...")
                    frontMatter = false;
                else if (FrontMatterTitle().Match(line) is { Success: true } title
                         && Cut(title.Groups["text"].Value.Trim().Trim('"', '\'')) is { Length: > 0 } named)
                    return named;

                continue;
            }

            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                fenced = !fenced;
                previous = null;
                continue;
            }

            if (fenced)
                continue;

            if (Atx().Match(line) is { Success: true } heading && Cut(heading.Groups["text"].Value) is { Length: > 0 } atx)
                return atx;

            if (previous is { Length: > 0 } && Setext().IsMatch(line) && Cut(previous) is { Length: > 0 } setext)
                return setext;

            previous = trimmed;
        }

        return Path.GetFileNameWithoutExtension(path);
    }

    private static string Cut(string text)
    {
        var flat = text.Trim().TrimEnd('#').Trim();
        return flat.Length <= 200 ? flat : flat[..199] + "…";
    }

    private static bool IsPage(string path) => path.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    private static bool IsImage(string path) =>
        ImageExtensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));

    private static bool IsUnderGit(string root, string path) =>
        Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).Contains(".git");

    private static bool IsLink(string path) => new DirectoryInfo(path).LinkTarget is not null;

    /// <summary>Whether the file, or any folder between it and the root, is a link.</summary>
    private static bool IsLinked(string root, string path)
    {
        if (new FileInfo(path).LinkTarget is not null)
            return true;

        for (var directory = Path.GetDirectoryName(path); directory is not null && directory.Length > root.Length;
             directory = Path.GetDirectoryName(directory))
        {
            if (IsLink(directory))
                return true;
        }

        return false;
    }

    private static string Describe(string folderName) =>
        folderName.Length == 0 ? "The repository's root" : $"'{folderName}'";

    private static string Size(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        >= 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes} bytes"
    };

    [GeneratedRegex(@"^ {0,3}#{1,6}[ \t]+(?<text>.+?)[ \t]*$")]
    private static partial Regex Atx();

    [GeneratedRegex(@"^ {0,3}(=+|-+)[ \t]*$")]
    private static partial Regex Setext();

    [GeneratedRegex(@"^title:[ \t]*(?<text>.+)$")]
    private static partial Regex FrontMatterTitle();
}
