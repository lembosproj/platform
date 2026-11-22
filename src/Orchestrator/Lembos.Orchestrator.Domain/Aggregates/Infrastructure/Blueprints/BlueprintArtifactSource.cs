using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// Where a blueprint version's artifact lives: a git repository at a ref, or an OCI artifact at a tag. There is one
/// record per type, each with only what its type has (ADR003).
/// </summary>
public abstract record BlueprintArtifactSource : PolymorphicValueObject<BlueprintArtifactSourceType>
{
    private protected BlueprintArtifactSource(string? path, string? digest)
    {
        Path = Normalize(path);
        Digest = Normalize(digest);
    }

    /// <summary>
    /// A directory inside the artifact — <c>charts/my-chart</c> in a repository, or one module of an OCI artifact
    /// bundling several.
    /// </summary>
    public string? Path { get; }

    /// <summary>
    /// A digest the author pinned, kept beside the ref or tag. A fetch that resolves to another digest is refused.
    /// </summary>
    public string? Digest { get; }

    /// <summary>
    /// Where the artifact is fetched from, as one address: the repository URL, or the registry host and package. A
    /// credential's prefix is matched against it.
    /// </summary>
    public abstract string Address { get; }

    public abstract BlueprintArtifactSource WithDigest(string? digest);

    /// <summary>The path and digest as the written coordinate carries them: <c>//path</c>, <c>@digest</c>.</summary>
    private protected string Suffixes(string at) =>
        $"{(Path is null ? string.Empty : $"//{Path}")}#{at}{(Digest is null ? string.Empty : $"@{Digest}")}";

    protected static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    protected static string Required(string? value, string message) =>
        Normalize(value) ?? throw new OrchestratorDomainException(message);
}

public sealed record GitSource : BlueprintArtifactSource
{
    public GitSource(string url, string @ref, string? path = null, string? digest = null) : base(path, digest)
    {
        Url = Required(url, "A git source needs the repository's URL.");

        // An absolute URL, or the SCP form git writes for SSH: git@github.com:acme/infra.
        if (!Uri.TryCreate(Url, UriKind.Absolute, out _) && !Url.Contains(':'))
            throw new OrchestratorDomainException($"'{Url}' is not a repository URL. One is written https://github.com/acme/infra.");

        Ref = Required(@ref, "A git source needs a ref: a branch, a tag or a commit.");
    }

    public string Url { get; }

    /// <summary>A branch, a tag or a commit SHA.</summary>
    public string Ref { get; }

    public override string Address => Url;

    public override BlueprintArtifactSourceType Type => BlueprintArtifactSourceType.Git;

    public override GitSource WithDigest(string? digest) => new(Url, Ref, Path, digest);

    /// <summary>The full coordinate, digest included. A blueprint version's content hash reads it.</summary>
    public override string ToString() => $"Git:{Url}{Suffixes(Ref)}";
}

/// <summary>An artifact in an OCI registry — a chart or a module bundle — at a tag.</summary>
public sealed record OciSource : BlueprintArtifactSource
{
    public OciSource(string registry, string package, string tag, string? path = null, string? digest = null)
        : base(path, digest)
    {
        Registry = Required(registry, "An OCI source needs its registry's host — ghcr.io.");
        Package = Required(package, "An OCI source needs the artifact's name in the registry — acme/charts/web.");
        Tag = Required(tag, "An OCI source needs a tag.");
    }

    /// <summary>
    /// The registry's host, with a path inside it where the registry has one, and the scheme Helm writes where the
    /// author wrote one: <c>ghcr.io</c>, <c>oci://ghcr.io/acme/charts</c>, or <c>http://</c> for a registry on a
    /// laptop.
    /// </summary>
    public string Registry { get; }

    /// <summary>The artifact's name in the registry — <c>my-org/my-chart</c>.</summary>
    public string Package { get; }

    public string Tag { get; }

    public override string Address => $"{Registry.TrimEnd('/')}/{Package.TrimStart('/')}";

    public override BlueprintArtifactSourceType Type => BlueprintArtifactSourceType.Oci;

    public override OciSource WithDigest(string? digest) => new(Registry, Package, Tag, Path, digest);

    /// <summary>The full coordinate, digest included. A blueprint version's content hash reads it.</summary>
    public override string ToString() => $"Oci:{Address}{Suffixes(Tag)}";
}
