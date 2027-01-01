using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;

/// <summary>A push to a repository, as the pipeline that ran on it tells it, and which sources it touched.</summary>
public sealed class DocumentationPush
{
    /// <summary>The longest ref a push may name: a source's longest, with <c>refs/heads/</c> before it.</summary>
    public static readonly int MaxRefLength = DocumentationSource.MaxRefLength + Branches.Length;

    private const string Branches = "refs/heads/";
    private const string Tags = "refs/tags/";

    private readonly GitRepositoryName _repository;
    private readonly string _ref;
    private readonly IReadOnlyList<string> _changedPaths;

    /// <param name="repository">The repository's address, in any form Git clones.</param>
    /// <param name="reference">The branch or tag pushed, with or without <c>refs/heads/</c> or <c>refs/tags/</c>.</param>
    /// <param name="changedPaths">
    /// The files the push changed, from the repository's root. Empty when the pipeline could not work them out, and then
    /// any file may have changed.
    /// </param>
    public DocumentationPush(string repository, string reference, IEnumerable<string> changedPaths)
    {
        _repository = GitRepositoryName.Of(repository)
                      ?? throw new OrchestratorDomainException(
                          $"'{repository}' is not a Git repository's address. Write it as https://host/path, "
                          + "ssh://git@host/path or git@host:path.");
        _ref = NameOf(reference.Trim());
        _changedPaths =
        [
            .. changedPaths.Select(FromTheRoot).Where(path => path.Length > 0)
        ];
    }

    /// <summary>Every way a source may have written the ref pushed.</summary>
    public IReadOnlyList<string> RefSpellings => [_ref, Branches + _ref, Tags + _ref];

    /// <summary>
    /// Whether the push may have changed what <paramref name="source"/> shows: it is the source's repository and ref, and
    /// the source's folder holds a changed file.
    /// </summary>
    public bool Touches(DocumentationSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        return _ref == NameOf(source.Ref)
               && _repository.Equals(GitRepositoryName.Of(source.Repository))
               && (_changedPaths.Count == 0 || _changedPaths.Any(path => Holds(source.Folder, path)));
    }

    // A list a pipeline makes itself, as with find, may start each path with ./
    private static string FromTheRoot(string path)
    {
        var normalized = DocumentationSnapshot.Normalize(path);
        return normalized.StartsWith("./", StringComparison.Ordinal) ? normalized[2..] : normalized;
    }

    // With the slash, so docs/api does not hold docs/apis/x.md.
    private static bool Holds(string folder, string path) =>
        folder.Length == 0 || path.StartsWith(folder + "/", StringComparison.Ordinal);

    private static string NameOf(string reference) =>
        reference.StartsWith(Branches, StringComparison.Ordinal) ? reference[Branches.Length..]
        : reference.StartsWith(Tags, StringComparison.Ordinal) ? reference[Tags.Length..]
        : reference;
}
