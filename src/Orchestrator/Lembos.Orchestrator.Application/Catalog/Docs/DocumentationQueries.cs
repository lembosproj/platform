using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;

namespace Lembos.Orchestrator.Application.Catalog.Docs;

/// <summary>Where an entity's documentation is read from.</summary>
/// <param name="Repository">The Git repository, as it is cloned.</param>
/// <param name="Ref">The branch or tag that is read.</param>
/// <param name="Folder">The folder of Markdown in the repository; empty for its root.</param>
/// <param name="FolderUrl">
/// The folder in the repository's web pages, where the host is one whose pages Lembos knows: GitHub and GitLab. Null
/// elsewhere.
/// </param>
public sealed record DocumentationSourceModel(string Repository, string Ref, string Folder, string? FolderUrl);

/// <summary>A page of the documentation, as its list shows it.</summary>
/// <param name="Path">Its path in the folder, which opens it.</param>
/// <param name="Title">Its first heading, or its file name where it has none.</param>
public sealed record DocumentationPageModel(string Path, string Title);

/// <summary>What the last successful read found.</summary>
/// <param name="Commit">The commit the ref named when it was read.</param>
/// <param name="Source">The source it was read from, which may differ from the source set now.</param>
/// <param name="Pages">The pages in the order they are listed: the folder's first page, then the rest by path.</param>
public sealed record DocumentationSnapshotModel(
    string Commit,
    DateTimeOffset ReadAt,
    DocumentationSourceModel Source,
    IReadOnlyList<DocumentationPageModel> Pages);

/// <summary>Why the last read failed. The documentation read before it is still shown.</summary>
public sealed record DocumentationFailureModel(string Message, DateTimeOffset FailedAt, DocumentationSourceModel Source);

/// <summary>
/// An entity's documentation: where it is read from, what the last successful read found, and why the last read
/// failed, if it did.
/// </summary>
/// <param name="Snapshot">The last successful read. Null until one succeeds.</param>
/// <param name="LastFailure">The last read, when it failed. A read that succeeds clears it.</param>
/// <param name="Reading">Whether a read is asked for or running. The documentation shown stays until one succeeds.</param>
public sealed record DocumentationModel(
    Guid Id,
    Guid SubjectId,
    DocumentationSourceModel? Source,
    DocumentationSnapshotModel? Snapshot,
    DocumentationFailureModel? LastFailure,
    bool Reading);

/// <summary>A heading of a page, for its outline.</summary>
/// <param name="Level">From 1, the page's title, to 6.</param>
/// <param name="Anchor">The heading's id in the page's HTML, which a link to <c>#anchor</c> opens at.</param>
public sealed record DocumentationHeadingModel(int Level, string Anchor, string Text);

/// <summary>One page of the documentation, rendered.</summary>
/// <param name="Html">
/// The page as HTML, rendered and made safe by Lembos: no HTML the page itself wrote, no scripts or styles, links only
/// to <c>https:</c>, <c>mailto:</c> or another page of the folder, and images only from the snapshot.
/// </param>
public sealed record DocumentationPageContentModel(
    string Path,
    string Title,
    string Html,
    IReadOnlyList<DocumentationHeadingModel> Headings);

/// <summary>The documentation an entity field shows, read as a batch for a page of entities.</summary>
public interface IDocumentationReadStore
{
    /// <summary>The documentation of each of the entities that has a source, by the entity's id.</summary>
    Task<IReadOnlyDictionary<Guid, DocumentationModel>> GetBySubjectIdsAsync(
        IReadOnlyList<Guid> subjectIds,
        CancellationToken ct = default);
}

/// <summary>A snapshot's pages, rendered for a reader.</summary>
public interface IDocumentationPages
{
    /// <summary>One page of the snapshot shown now; null where the snapshot has no such page.</summary>
    /// <param name="path">The page's path in the folder; null for the folder's first page.</param>
    /// <param name="pageHref">
    /// What a link to another page of the folder points to, with <c>{path}</c> where the page's path goes. Null links to
    /// the page's path itself.
    /// </param>
    Task<DocumentationPageContentModel?> ReadPageAsync(
        Guid documentationId,
        string? path,
        string? pageHref,
        CancellationToken ct = default);
}

/// <summary>
/// Where a documentation snapshot's pages and images are kept: in the transcript store, encrypted, under the read
/// that found them (ADR013).
/// </summary>
/// <remarks>
/// Behind the Orchestrator only, as transcripts are (ADR002). Keys are built from ids and numbers, never from a path a
/// repository chose. Every write replaces what is at its key, so a file sent twice is kept once.
/// </remarks>
public interface IDocumentationStore
{
    Task WriteAsync(Guid documentationId, Guid readId, int index, byte[] content, CancellationToken ct = default);

    /// <returns>Null where there is no such file.</returns>
    Task<byte[]?> ReadAsync(Guid documentationId, Guid readId, int index, CancellationToken ct = default);

    /// <summary>Removes the files of every read of the documentation except those in <paramref name="keep"/>.</summary>
    Task RemoveAllButAsync(Guid documentationId, IReadOnlyCollection<Guid> keep, CancellationToken ct = default);
}

/// <summary>What a running read reads, and up to which limits.</summary>
public sealed record DocumentationReadModel(
    Guid DocumentationId,
    Guid ReadId,
    string Repository,
    string Ref,
    string Folder,
    int MaxPages,
    long MaxPageBytes,
    long MaxImageBytes,
    long MaxSnapshotBytes);

/// <summary>
/// What a documentation read checks out, and the limits the folder is read up to. Null where the read is no longer
/// the one running.
/// </summary>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record GetDocumentationReadQuery(Guid DocumentationId, Guid ReadId)
    : IQuery<GetDocumentationReadQuery, DocumentationReadModel?>;

internal sealed class GetDocumentationReadQueryHandler(IDocumentationReader documentation, DocumentationLimits limits)
    : IRequestHandler<GetDocumentationReadQuery, ValueTask<DocumentationReadModel?>>
{
    public async ValueTask<DocumentationReadModel?> Handle(GetDocumentationReadQuery request, CancellationToken cancellationToken)
    {
        if (await documentation.GetByIdAsync(request.DocumentationId, cancellationToken) is not { } found
            || found.ReadId != request.ReadId
            || found.Source is not { } source)
            return null;

        return new DocumentationReadModel(
            found.Id, request.ReadId, source.Repository, source.Ref, source.Folder,
            limits.MaxPages, limits.MaxPageBytes, limits.MaxImageBytes, limits.MaxSnapshotBytes);
    }
}

/// <summary>Links to a documentation folder in its host's web pages.</summary>
public static class RepositoryLinks
{
    /// <summary>
    /// The folder at the ref on GitHub or GitLab, from the address it is cloned at, HTTPS or SSH. Null for any other
    /// host, whose pages Lembos does not know.
    /// </summary>
    public static string? FolderUrl(DocumentationSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (WebAddress(source.Repository) is not { } web)
            return null;

        var tree = web.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ? "tree" : "-/tree";
        var folder = source.Folder.Length == 0 ? string.Empty : $"/{source.Folder}";

        return $"https://{web.Host}/{web.Path}/{tree}/{Uri.EscapeDataString(source.Ref).Replace("%2F", "/", StringComparison.Ordinal)}{folder}";
    }

    private static (string Host, string Path)? WebAddress(string repository)
    {
        string host;
        string path;

        if (repository.StartsWith("git@", StringComparison.OrdinalIgnoreCase) && repository.IndexOf(':') is > 4 and var colon)
        {
            host = repository[4..colon];
            path = repository[(colon + 1)..];
        }
        else if (Uri.TryCreate(repository, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "ssh")
        {
            host = uri.Host;
            path = uri.AbsolutePath;
        }
        else
        {
            return null;
        }

        if (!host.Equals("github.com", StringComparison.OrdinalIgnoreCase) && !host.Equals("gitlab.com", StringComparison.OrdinalIgnoreCase))
            return null;

        path = path.Trim('/');

        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            path = path[..^4];

        return path.Length == 0 ? null : (host.ToLowerInvariant(), path);
    }
}
