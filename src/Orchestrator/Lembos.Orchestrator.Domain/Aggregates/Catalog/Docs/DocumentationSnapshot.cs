using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.SeedWork.EventWording;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;

/// <summary>One file of a snapshot: a Markdown page, or an image a page may show.</summary>
/// <param name="Index">
/// Where the file is kept in the snapshot. The store's keys are built from ids and numbers only, never from a path a
/// repository chose.
/// </param>
/// <param name="Path">Where it is in the folder, with forward slashes and no slash at the start.</param>
/// <param name="Title">A page's first heading, or its file name where it has none. Null for an image.</param>
/// <param name="Bytes">How large it is.</param>
public sealed record DocumentationFile(int Index, string Path, string? Title, long Bytes)
{
    /// <summary>The image types a page may show. Anything else in the folder is not part of the documentation.</summary>
    public static readonly IReadOnlyList<string> ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp"];

    public const string PageExtension = ".md";

    public bool IsPage => IsPagePath(Path);

    public static bool IsPagePath(string path) => path.EndsWith(PageExtension, StringComparison.OrdinalIgnoreCase);

    public static bool IsImagePath(string path) =>
        ImageExtensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// How much of a folder is read. A folder over any of them is not read, and the failure names the limit, so the
/// documentation is never half shown.
/// </summary>
/// <remarks>Each is a setting of the installation; these are its defaults.</remarks>
public sealed record DocumentationLimits(int MaxPages, long MaxPageBytes, long MaxImageBytes, long MaxSnapshotBytes)
{
    public static readonly DocumentationLimits Default = new(500, 2 * 1024 * 1024, 5 * 1024 * 1024, 50 * 1024 * 1024);

    /// <summary>Why <paramref name="files"/> are more than these limits allow; null when they are within them.</summary>
    public string? Exceeded(IReadOnlyCollection<DocumentationFile> files)
    {
        var pages = files.Count(file => file.IsPage);

        if (pages > MaxPages)
            return $"The folder has {Count(pages, "page")}, and at most {Number(MaxPages)} are read.";

        if (files.FirstOrDefault(file => file.IsPage && file.Bytes > MaxPageBytes) is { } page)
            return $"The page {page.Path} is {Size(page.Bytes)}, and a page is read up to {Size(MaxPageBytes)}.";

        if (files.FirstOrDefault(file => !file.IsPage && file.Bytes > MaxImageBytes) is { } image)
            return $"The image {image.Path} is {Size(image.Bytes)}, and an image is read up to {Size(MaxImageBytes)}.";

        var total = files.Sum(file => file.Bytes);

        return total > MaxSnapshotBytes
            ? $"The folder's pages and images are {Size(total)}, and a folder is read up to {Size(MaxSnapshotBytes)}."
            : null;
    }
}

/// <summary>What one successful read of a documentation source found, pinned to the commit it read.</summary>
/// <remarks>
/// The database keeps what is listed; the pages and images themselves are kept in the transcript store under
/// <see cref="ReadId"/> (ADR013), because they would grow the database with every read.
/// </remarks>
public sealed class DocumentationSnapshot : ValueObject
{
    private readonly List<DocumentationFile> _files = [];

    /// <summary>The read that made it, which is also where its files are kept.</summary>
    public Guid ReadId { get; private set; }

    /// <summary>The commit the ref named when it was read.</summary>
    public string Commit { get; private set; } = null!;

    /// <summary>The source it was read from. It may differ from the source set now, until a read of that succeeds.</summary>
    public DocumentationSource Source { get; private set; } = null!;

    public DateTimeOffset ReadAt { get; private set; }

    /// <summary>Every page and image, in the order the pages are listed.</summary>
    public IReadOnlyList<DocumentationFile> Files => _files.AsReadOnly();

    /// <summary>The pages in the order they are listed, as a tree is read (<see cref="Ordered"/>).</summary>
    /// <remarks>Ordered when read, so a snapshot kept before the order changed lists its pages in the order now.</remarks>
    public IEnumerable<DocumentationFile> Pages => Ordered(_files).Where(file => file.IsPage);

    /// <summary>The page a reader opens first; null when the folder has no page.</summary>
    public DocumentationFile? FirstPage => Pages.FirstOrDefault();

    // EF Core
    private DocumentationSnapshot() { }

    internal DocumentationSnapshot(
        Guid readId,
        string commit,
        DocumentationSource source,
        DateTimeOffset readAt,
        IEnumerable<DocumentationFile> files)
    {
        if (string.IsNullOrWhiteSpace(commit))
            throw new OrchestratorDomainException("A read names the commit it was made at.");

        ReadId = readId;
        Commit = commit.Trim();
        Source = source;
        ReadAt = readAt;
        _files.AddRange(Ordered(files));
    }

    public DocumentationFile? Find(string path) =>
        _files.FirstOrDefault(file => string.Equals(file.Path, Normalize(path), StringComparison.Ordinal));

    /// <summary>A path as the snapshot holds it: forward slashes and no slash at the start.</summary>
    public static string Normalize(string path) => path.Trim().Replace('\\', '/').TrimStart('/');

    /// <summary>
    /// The pages as a tree is read, folder by folder: each folder's <c>index.md</c>, or else its <c>README.md</c>, first,
    /// then its other pages by name, so a team orders pages as it already would, with <c>01-</c> and <c>02-</c>, then
    /// its folders by name, each in the same order. Images follow, by path.
    /// </summary>
    internal static IEnumerable<DocumentationFile> Ordered(IEnumerable<DocumentationFile> files)
    {
        var all = files.ToList();

        foreach (var page in InFolder(all.Where(file => file.IsPage).ToList(), string.Empty))
            yield return page;

        foreach (var image in all.Where(file => !file.IsPage).OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase))
            yield return image;
    }

    /// <summary>The pages under <paramref name="folder"/>, its own first, in the order of <see cref="Ordered"/>.</summary>
    private static IEnumerable<DocumentationFile> InFolder(IReadOnlyList<DocumentationFile> pages, string folder)
    {
        var prefix = folder.Length == 0 ? string.Empty : folder + "/";
        var under = pages.Where(page => page.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();

        var own = under
            .Where(page => !page.Path[prefix.Length..].Contains('/'))
            .OrderBy(page => FirstPageRank(page.Path[prefix.Length..]))
            .ThenBy(page => page.Path, StringComparer.OrdinalIgnoreCase);

        foreach (var page in own)
            yield return page;

        var folders = under
            .Select(page => page.Path[prefix.Length..])
            .Where(rest => rest.Contains('/'))
            .Select(rest => prefix + rest[..rest.IndexOf('/')])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase);

        foreach (var inner in folders)
        {
            foreach (var page in InFolder(under, inner))
                yield return page;
        }
    }

    /// <summary>A folder's <c>index.md</c> before its <c>README.md</c>, and both before its other pages.</summary>
    private static int FirstPageRank(string name) =>
        name.Equals("index.md", StringComparison.OrdinalIgnoreCase) ? 0
        : name.Equals("README.md", StringComparison.OrdinalIgnoreCase) ? 1
        : 2;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return ReadId;
        yield return Commit;
        yield return Source;
        yield return ReadAt;

        foreach (var file in _files)
            yield return file;
    }
}

/// <summary>Why the last read of a source failed, and when. The snapshot read before it is still shown.</summary>
public sealed class DocumentationReadFailure : ValueObject
{
    public const int MaxMessageLength = 2000;

    public string Message { get; private set; } = null!;

    public DateTimeOffset FailedAt { get; private set; }

    /// <summary>The source the failed read was of.</summary>
    public DocumentationSource Source { get; private set; } = null!;

    // EF Core
    private DocumentationReadFailure() { }

    internal DocumentationReadFailure(string message, DateTimeOffset failedAt, DocumentationSource source)
    {
        var said = string.IsNullOrWhiteSpace(message) ? "The documentation could not be read." : message.Trim();
        Message = said.Length > MaxMessageLength ? said[..(MaxMessageLength - 1)] + "…" : said;
        FailedAt = failedAt;
        Source = source;
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Message;
        yield return FailedAt;
        yield return Source;
    }
}
