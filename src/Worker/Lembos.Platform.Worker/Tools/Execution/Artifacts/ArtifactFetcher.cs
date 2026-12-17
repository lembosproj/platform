using System.Text.RegularExpressions;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using LibGit2Sharp;
using LibGit2Sharp.Handlers;

namespace Lembos.Platform.Worker.Tools.Execution.Artifacts;

/// <summary>Where a blueprint version's module or chart lives.</summary>
/// <param name="BlueprintVersionId">
/// The version it belongs to. Source access is issued against this version, so the Orchestrator, not whoever holds
/// the coordinate, decides which credential opens it.
/// </param>
/// <param name="SlotLevel">
/// Whether this is the version's slot level — what each slot builds — rather than its own.
/// </param>
/// <param name="Candidate">
/// Whether this is a source that a draft's author proposed and that a check has not found yet. The credential is
/// still issued against the version, from the coordinate that the Orchestrator holds for it.
/// </param>
/// <param name="Documentation">
/// The documentation read this checks out, instead of a blueprint version. Source access is issued against the read,
/// from the source the Orchestrator records for it.
/// </param>
public sealed record ArtifactCoordinate(
    string SourceType,
    string Location,
    string? Package,
    string Reference,
    string? Digest,
    string? Path,
    Guid? BlueprintVersionId = null,
    bool SlotLevel = false,
    bool Candidate = false,
    DocumentationReadKey? Documentation = null);

/// <summary>A documentation read, as source access is issued against it.</summary>
public sealed record DocumentationReadKey(Guid DocumentationId, Guid ReadId);

/// <summary>What a fetch produced.</summary>
/// <param name="ModuleDirectory">The directory holding the module itself, after any subpath.</param>
/// <param name="ResolvedDigest">What the reference actually resolved to.</param>
public sealed record FetchedArtifact(string ModuleDirectory, string ResolvedDigest);

/// <summary>
/// Fetches a blueprint version's artifact at exactly the reference it pins. For a check, it finds out whether it
/// could, and downloads only as much as the question needs.
/// </summary>
/// <remarks>
/// The pin is the point. A version records a tag or a commit. Resolving it here, rather than letting Terraform fetch
/// a module source at apply time, makes "this work applied this module or chart" a fact. Without it, that is only a
/// claim about whatever the tag pointed at that day. When the version also pins a digest, a mismatch is refused
/// rather than warned about: the artifact moved under a reference that is meant to be immutable.
/// <para>
/// <b>As little as possible, in two steps.</b> The remote's reference listing, which is what <c>git ls-remote</c>
/// reads, says whether the reference exists and which commit it names. It costs no download. Only when something has
/// to be read from inside the commit, such as a step's files or a check of a path, is that one commit fetched,
/// shallowly, with no history. libgit2 cannot leave the files out of a fetch the way git's partial clone does, so a
/// fetch is one snapshot of the repository, never its history.
/// </para>
/// </remarks>
internal sealed partial class ArtifactFetcher(ILogger<ArtifactFetcher> logger, OciArtifactFetcher oci)
{
    private const string PinnedRef = "refs/lembos/pinned";

    /// <summary>
    /// Makes libgit2 read no git configuration except the repository's own. It takes effect once per process.
    /// </summary>
    /// <remarks>
    /// libgit2 reads the host user's global, XDG and system git config, as <c>git</c> does. A developer's
    /// <c>url.ssh://git@github.com/.insteadOf https://github.com/</c> would turn every fetch on a laptop into an SSH
    /// fetch with no key, while the same worker in its image fetches over HTTPS. What a fetch does is decided by the
    /// coordinate and the credential issued for it, never by the machine that the worker runs on.
    /// </remarks>
    internal static void EnsureIsolated() => _ = Isolation.Value;

    private static readonly Lazy<bool> Isolation = new(() =>
    {
        var empty = Path.Combine(Path.GetTempPath(), "lembos-gitconfig-none");
        Directory.CreateDirectory(empty);

        foreach (var level in new[] { ConfigurationLevel.Global, ConfigurationLevel.Xdg, ConfigurationLevel.System, ConfigurationLevel.ProgramData })
            GlobalSettings.SetConfigSearchPaths(level, empty);

        return true;
    });

    /// <summary>Fetches the artifact and checks it out, for a tool step to use.</summary>
    /// <param name="credential">What to authenticate with, or null to fetch anonymously.</param>
    /// <param name="presented">
    /// Called when the transport actually presents <paramref name="credential"/>. A host that never asks for one,
    /// such as a public repository, never makes the transport present it.
    /// </param>
    public Task<FetchedArtifact> FetchAsync(
        ArtifactCoordinate coordinate,
        string intoDirectory,
        ArtifactCredential? credential = null,
        CancellationToken ct = default,
        Action? presented = null) =>
        IsOci(coordinate)
            ? oci.FetchAsync(coordinate, intoDirectory, credential, presented, ct)
            : OnGitThread(coordinate, credential, presented, ct,
                () => Fetch(coordinate, intoDirectory, credential, presented, checkout: true));

    /// <summary>
    /// Confirms that the artifact is there as the coordinate names it: the reference, the pinned digest and the path.
    /// It fetches one commit into <paramref name="scratchDirectory"/> only when the listing alone cannot say.
    /// </summary>
    public Task<FetchedArtifact> InspectAsync(
        ArtifactCoordinate coordinate,
        string scratchDirectory,
        ArtifactCredential? credential = null,
        CancellationToken ct = default,
        Action? presented = null) =>
        IsOci(coordinate)
            ? oci.InspectAsync(coordinate, scratchDirectory, credential, presented, ct)
            : OnGitThread(coordinate, credential, presented, ct,
                () => Fetch(coordinate, scratchDirectory, credential, presented, checkout: false));

    private static bool IsOci(ArtifactCoordinate coordinate) => BlueprintTools.IsOci(coordinate);

    /// <summary>
    /// Runs <paramref name="work"/> on a thread of its own, with the SSH key, if there is one, set for exactly this
    /// call.
    /// </summary>
    /// <remarks>
    /// libgit2 has no asynchronous API, so a fetch holds whatever thread runs it for as long as the network takes. On
    /// the shared pool, a handful of concurrent fetches would starve the HTTP calls back to the Orchestrator until
    /// they time out.
    /// </remarks>
    private static Task<FetchedArtifact> OnGitThread(
        ArtifactCoordinate coordinate,
        ArtifactCredential? credential,
        Action? presented,
        CancellationToken ct,
        Func<FetchedArtifact> work)
    {
        if (!string.Equals(coordinate.SourceType, "Git", StringComparison.OrdinalIgnoreCase))
        {
            // Refused here rather than half-attempted, so a source of a type nothing fetches fails with the reason
            // instead of an obscure git error.
            throw new NotSupportedException(
                $"'{coordinate.SourceType}' artifacts cannot be fetched. Blueprints resolve from git or an OCI registry.");
        }

        ct.ThrowIfCancellationRequested();
        EnsureIsolated();

        return Task.Factory.StartNew(
            () => SshTransport.Using(credential as SshArtifactCredential, presented, work),
            ct,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    private FetchedArtifact Fetch(
        ArtifactCoordinate coordinate,
        string directory,
        ArtifactCredential? credential,
        Action? presented,
        bool checkout)
    {
        var url = GitUrl(coordinate.Location);
        var credentials = Credentials(credential, presented);

        logger.LogInformation("Resolving {Reference} in {Location}", coordinate.Reference, coordinate.Location);

        var remote = ResolveRemote(url, coordinate, credentials);

        if (remote.Commit is { } listed)
            EnsurePinned(coordinate, listed);

        // The listing has answered everything a check without a path asks: the reference exists, and names the
        // commit the version pinned. Nothing is downloaded.
        if (!checkout && coordinate.Path is null && remote.Commit is { } resolved)
            return new FetchedArtifact(directory, resolved);

        Directory.CreateDirectory(directory);

        using var repository = new Repository(Repository.Init(directory, isBare: !checkout));
        repository.Network.Remotes.Add("origin", url);

        logger.LogInformation(
            "Fetching {Reference} from {Location}, one commit deep", coordinate.Reference, coordinate.Location);

        var commit = FetchCommit(repository, coordinate, remote, credentials);
        EnsurePinned(coordinate, commit.Sha);

        if (coordinate.Path is { Length: > 0 } path && commit[path.Trim('/')] is null)
        {
            throw new ArtifactFetchException(
                ArtifactFetchFailure.PathNotFound,
                $"'{path}' does not exist in {coordinate.Location} at {coordinate.Reference}.",
                commit.Sha);
        }

        if (!checkout)
            return new FetchedArtifact(directory, commit.Sha);

        Commands.Checkout(repository, commit, new CheckoutOptions { CheckoutModifiers = CheckoutModifiers.Force });

        return new FetchedArtifact(
            string.IsNullOrWhiteSpace(coordinate.Path) ? directory : Path.Combine(directory, coordinate.Path),
            commit.Sha);
    }

    /// <summary>What the remote's listing says a reference is.</summary>
    /// <param name="FetchRef">The reference to fetch by, or null for a bare commit, which has none.</param>
    /// <param name="Commit">The commit it names, or null for a bare commit not yet seen.</param>
    private sealed record RemoteReference(string? FetchRef, string? Commit);

    /// <summary>
    /// The commit a reference names, from the remote's listing alone.
    /// </summary>
    /// <remarks>
    /// Tags first, because a blueprint's reference is almost always a tag, such as <c>eks-cluster/v1.0.0</c>. An
    /// annotated tag is listed twice: as the annotation object, and peeled (<c>^{}</c>) as the commit it wraps. The
    /// peeled entry is what a pinned digest is compared against. A lightweight tag has no peeled entry, because it
    /// already names the commit.
    /// </remarks>
    private static RemoteReference ResolveRemote(string url, ArtifactCoordinate coordinate, CredentialsHandler? credentials)
    {
        var reference = coordinate.Reference.Trim();

        var listing = Repository.ListRemoteReferences(url, credentials)
            .Where(entry => entry.TargetIdentifier is not null)
            .ToDictionary(entry => entry.CanonicalName, entry => entry.TargetIdentifier, StringComparer.Ordinal);

        if (listing.TryGetValue($"refs/tags/{reference}", out var tag))
        {
            return new RemoteReference(
                $"refs/tags/{reference}",
                listing.GetValueOrDefault($"refs/tags/{reference}^{{}}") ?? tag);
        }

        if (listing.TryGetValue($"refs/heads/{reference}", out var branch))
            return new RemoteReference($"refs/heads/{reference}", branch);

        if (listing.TryGetValue(reference, out var qualified))
            return new RemoteReference(reference, listing.GetValueOrDefault($"{reference}^{{}}") ?? qualified);

        if (CommitId().IsMatch(reference))
            return new RemoteReference(FetchRef: null, Commit: reference.Length == 40 ? reference.ToLowerInvariant() : null);

        throw new ArtifactFetchException(
            ArtifactFetchFailure.ReferenceNotFound,
            $"'{coordinate.Reference}' is not a tag, branch or commit in {coordinate.Location}.");
    }

    /// <summary>
    /// The one commit, fetched without its history.
    /// </summary>
    /// <remarks>
    /// A bare commit has no reference to fetch by. Hosts that allow asking for a commit by id (GitHub, GitLab) are
    /// asked for it, one commit deep. From a host that refuses, the whole repository is fetched instead.
    /// </remarks>
    private static Commit FetchCommit(
        Repository repository,
        ArtifactCoordinate coordinate,
        RemoteReference remote,
        CredentialsHandler? credentials)
    {
        var options = new FetchOptions { Depth = 1, TagFetchMode = TagFetchMode.None, CredentialsProvider = credentials };

        if (remote.FetchRef is { } fetchRef)
        {
            Commands.Fetch(repository, "origin", [$"+{fetchRef}:{PinnedRef}"], options, logMessage: null);
            return repository.Refs[PinnedRef]!.ResolveToDirectoryTarget();
        }

        var id = coordinate.Reference.Trim();

        try
        {
            Commands.Fetch(repository, "origin", [$"+{id}:{PinnedRef}"], options, logMessage: null);
        }
        catch (LibGit2SharpException)
        {
            Commands.Fetch(
                repository,
                "origin",
                ["+refs/heads/*:refs/remotes/origin/*", "+refs/tags/*:refs/tags/*"],
                new FetchOptions { TagFetchMode = TagFetchMode.All, CredentialsProvider = credentials },
                logMessage: null);
        }

        return repository.Lookup<Commit>(id)
            ?? throw new ArtifactFetchException(
                ArtifactFetchFailure.ReferenceNotFound,
                $"'{coordinate.Reference}' is not a commit in {coordinate.Location}.");
    }

    private static void EnsurePinned(ArtifactCoordinate coordinate, string resolved)
    {
        if (coordinate.Digest is { Length: > 0 } pinned
            && !string.Equals(pinned, resolved, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArtifactFetchException(
                ArtifactFetchFailure.DigestMismatch,
                $"'{coordinate.Reference}' resolves to {resolved}, but this version pins {pinned}. "
                + "The artifact moved under a reference meant to be immutable.",
                resolved);
        }
    }

    /// <summary>
    /// The HTTPS credential, handed to libgit2 when — and only when — the server asks for one.
    /// </summary>
    private static CredentialsHandler? Credentials(ArtifactCredential? credential, Action? presented) =>
        credential is HttpsArtifactCredential https
            ? (_, _, _) =>
            {
                presented?.Invoke();
                return new UsernamePasswordCredentials { Username = https.Username, Password = https.Secret };
            }
    : null;

    /// <summary>
    /// The address that libgit2 is given. Git's short SSH form, <c>git@host:path</c>, is written as the
    /// <c>ssh://</c> URL that the registered SSH transport handles.
    /// </summary>
    internal static string GitUrl(string location)
    {
        var value = location.Trim();

        if (value.Contains("://", StringComparison.Ordinal))
            return value;

        var colon = value.IndexOf(':', StringComparison.Ordinal);
        var slash = value.IndexOf('/', StringComparison.Ordinal);

        return colon > 0 && (slash < 0 || colon < slash) && value.Contains('@', StringComparison.Ordinal)
            ? $"ssh://{value[..colon]}/{value[(colon + 1)..].TrimStart('/')}"
            : value;
    }

    [GeneratedRegex("^[0-9a-fA-F]{7,40}$")]
    private static partial Regex CommitId();
}

/// <summary>Which of the ways a fetch can reach the repository and still not produce the artifact.</summary>
public enum ArtifactFetchFailure
{
    ReferenceNotFound = 1,
    DigestMismatch = 2,
    PathNotFound = 3
}

/// <summary>
/// The repository answered, and what it holds is not what the coordinate names.
/// </summary>
/// <remarks>
/// Typed rather than told apart by message, because a connection check records each failure as a different status.
/// A missing tag and a moved one are different findings with different fixes. It is still an
/// <see cref="InvalidOperationException"/>, so a step that only needs to fail keeps treating it as one.
/// </remarks>
public sealed class ArtifactFetchException(ArtifactFetchFailure failure, string message, string? resolvedDigest = null)
    : InvalidOperationException(message)
{
    public ArtifactFetchFailure Failure { get; } = failure;

    /// <summary>What the reference resolved to, where it resolved at all.</summary>
    public string? ResolvedDigest { get; } = resolvedDigest;
}

internal static class ReferenceExtensions
{
    /// <summary>The commit a fetched reference names, through an annotated tag where there is one.</summary>
    public static Commit ResolveToDirectoryTarget(this Reference reference) =>
        reference.ResolveToDirectReference().Target.Peel<Commit>()
        ?? throw new InvalidOperationException($"'{reference.CanonicalName}' does not name a commit.");
}
