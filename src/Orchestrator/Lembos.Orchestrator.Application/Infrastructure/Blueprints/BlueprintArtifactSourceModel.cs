using Lembos.Core;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Infrastructure.Blueprints;

// ── Read models ──

/// <summary>
/// Where a blueprint version's artifact lives, read with a fragment per type of source: a git repository at a ref, or
/// an OCI artifact at a tag.
/// </summary>
/// <param name="Type">A <c>BlueprintArtifactSourceType</c>: <c>Git</c> or <c>Oci</c>.</param>
/// <param name="Address">
/// Where it is fetched from, as one address. A credential's prefix is matched against this address.
/// </param>
/// <param name="Path">A directory inside the artifact.</param>
/// <param name="Digest">A digest the author pinned. A fetch that resolves to another digest is refused.</param>
public abstract record BlueprintArtifactSourceModel(string Type, string Address, string? Path, string? Digest);

/// <param name="Ref">A branch, a tag or a commit SHA.</param>
public sealed record GitSourceModel(string Address, string? Path, string? Digest, string Url, string Ref)
    : BlueprintArtifactSourceModel(nameof(BlueprintArtifactSourceType.Git), Address, Path, Digest);

/// <param name="Registry">
/// The registry's host, with a path in it where it has one — <c>ghcr.io</c>, <c>oci://ghcr.io/acme/charts</c>.
/// </param>
/// <param name="Package">The artifact's name in the registry — <c>acme/charts/web</c>.</param>
public sealed record OciSourceModel(string Address, string? Path, string? Digest, string Registry, string Package, string Tag)
    : BlueprintArtifactSourceModel(nameof(BlueprintArtifactSourceType.Oci), Address, Path, Digest);

// ── Inputs ──
//
// A source on the way in: an object with exactly one member set, named for its type — `{ oci: { registry, package,
// tag } }`. The schema says so with @oneOf, configured in the GraphQL project because this layer references no
// transport; the mapping below refuses any other count as well.

/// <summary>Where a blueprint version's artifact lives: exactly one member set, named for its type.</summary>
public sealed record BlueprintArtifactSourceInput(GitSourceInput? Git = null, OciSourceInput? Oci = null);

/// <param name="Url">The repository's URL — https://github.com/acme/infra, or git@github.com:acme/infra.</param>
/// <param name="Ref">A branch, a tag or a commit SHA.</param>
/// <param name="Path">A directory inside the repository.</param>
/// <param name="Digest">A pinned commit that the ref must resolve to.</param>
public sealed record GitSourceInput(string Url, string Ref, string? Path = null, string? Digest = null);

/// <param name="Registry">
/// The registry's host, with a path in it where it has one — <c>ghcr.io</c>, <c>oci://ghcr.io/acme/charts</c>.
/// </param>
/// <param name="Package">The artifact's name in the registry — <c>acme/charts/web</c>.</param>
/// <param name="Path">One module, when the artifact bundles several.</param>
/// <param name="Digest">A pinned manifest digest that the tag must resolve to.</param>
public sealed record OciSourceInput(string Registry, string Package, string Tag, string? Path = null, string? Digest = null);

/// <summary>
/// Maps a source input to a source through the source's own constructors, and maps a source to its read model.
/// </summary>
public static class BlueprintArtifactSourceMapping
{
    internal static BlueprintArtifactSource ToSource(BlueprintArtifactSourceInput? input)
    {
        var given = input is null ? 0 : (input.Git is null ? 0 : 1) + (input.Oci is null ? 0 : 1);

        return given == 1
            ? input switch
            {
                { Git: { } git } => new GitSource(git.Url, git.Ref, git.Path, git.Digest),
                { Oci: { } oci } => new OciSource(oci.Registry, oci.Package, oci.Tag, oci.Path, oci.Digest),
                _ => throw new InvalidOperationException("One member is set; it was counted.")
            }
            : throw new OrchestratorDomainException(
                $"A source is given as one type — git or oci — and {(given == 0 ? "none was given" : $"{given} were given")}.");
    }

    public static BlueprintArtifactSourceModel ToModel(BlueprintArtifactSource source) => source switch
    {
        GitSource git => new GitSourceModel(git.Address, git.Path, git.Digest, git.Url, git.Ref),
        OciSource oci => new OciSourceModel(oci.Address, oci.Path, oci.Digest, oci.Registry, oci.Package, oci.Tag),
        _ => throw new InvalidOperationException($"No read model for {Article.Before(source.Type)} source.")
    };
}
