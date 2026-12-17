using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Catalog.Docs;

/// <summary>
/// Where an entity's documentation is kept: a Git repository, a branch or tag in it, and a folder of Markdown.
/// </summary>
/// <remarks>
/// A ref, never a commit pinned per version: most catalog entities have no versions, and what is shown is the last read
/// of the ref, with the commit it found.
/// </remarks>
public sealed class DocumentationSource : ValueObject
{
    public const int MaxRepositoryLength = 2048;
    public const int MaxRefLength = 255;
    public const int MaxFolderLength = 1024;

    /// <summary>
    /// The repository as it is cloned: <c>https://…</c>, <c>ssh://…</c> or <c>git@host:path</c>. Source access matches
    /// it against the URL prefixes of the credentials (ADR018).
    /// </summary>
    public string Repository { get; private set; } = null!;

    /// <summary>The branch or tag that is read.</summary>
    public string Ref { get; private set; } = null!;

    /// <summary>The folder in the repository, with no slash at either end. Empty for the repository's root.</summary>
    public string Folder { get; private set; } = null!;

    // EF Core
    private DocumentationSource() { }

    public DocumentationSource(string repository, string reference, string? folder)
    {
        Repository = RepositoryOf(repository);
        Ref = RefOf(reference);
        Folder = FolderOf(folder);
    }

    /// <summary>
    /// A copy, for the snapshot and the failure to hold. An EF owned type held by two owners at once cannot tell which
    /// owner a change belongs to.
    /// </summary>
    internal DocumentationSource Copy() => new(Repository, Ref, Folder);

    /// <summary>
    /// The source as source access matches it: a Git source of the repository, so the credentials that open a
    /// blueprint's repository open its documentation (ADR018).
    /// </summary>
    public GitSource ToGitSource() => new(Repository, Ref, Folder.Length == 0 ? null : Folder);

    /// <summary>The repository's address and the place in it, as a reader recognises it.</summary>
    public override string ToString() =>
        Folder.Length == 0 ? $"{Repository} at {Ref}" : $"{Repository} at {Ref}, in {Folder}";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Repository;
        yield return Ref;
        yield return Folder;
    }

    private static string RepositoryOf(string? repository)
    {
        var value = repository?.Trim().TrimEnd('/') ?? string.Empty;

        if (value.Length == 0)
            throw new OrchestratorDomainException("A documentation source names the repository it is read from.");

        if (value.Length > MaxRepositoryLength)
            throw new OrchestratorDomainException($"A repository's address is at most {MaxRepositoryLength} characters.");

        if (value.Any(char.IsWhiteSpace))
            throw new OrchestratorDomainException($"'{value}' is not a repository's address: it contains a space.");

        var known = value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || value.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)
                    || (value.Contains('@') && value.Contains(':') && !value.Contains("://", StringComparison.Ordinal));

        if (!known)
        {
            throw new OrchestratorDomainException(
                $"'{value}' is not a Git repository's address. Write it as it is cloned: https://host/path, "
                + "ssh://git@host/path or git@host:path.");
        }

        return value;
    }

    private static string RefOf(string? reference)
    {
        var value = reference?.Trim() ?? string.Empty;

        if (value.Length == 0)
            throw new OrchestratorDomainException("A documentation source names the branch or tag it is read at.");

        if (value.Length > MaxRefLength)
            throw new OrchestratorDomainException($"A branch or tag is at most {MaxRefLength} characters.");

        if (value.Any(char.IsWhiteSpace) || value.Contains("..", StringComparison.Ordinal) || value.StartsWith('-'))
            throw new OrchestratorDomainException($"'{value}' is not a branch or tag Git accepts.");

        return value;
    }

    private static string FolderOf(string? folder)
    {
        var value = (folder ?? string.Empty).Trim().Replace('\\', '/').Trim('/');

        if (value.Length > MaxFolderLength)
            throw new OrchestratorDomainException($"A folder is at most {MaxFolderLength} characters.");

        // A folder outside the repository, or one written two ways, would read something else than it says.
        if (value.Split('/').Any(segment => segment is "." or ".." || (segment.Length == 0 && value.Length > 0)))
        {
            throw new OrchestratorDomainException(
                $"'{value}' is not a folder inside the repository. Write it from the repository's root, as docs or "
                + "services/payments/docs.");
        }

        return value;
    }
}
