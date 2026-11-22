using Lembos.Core;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using StrawberryShake;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// Which tool builds which level of a blueprint version, and where that level's artifact is fetched from.
/// </summary>
internal static class BlueprintTools
{
    /// <summary>The name that the API gives an environment blueprint's slot level.</summary>
    private const string SlotLevel = "Slot";

    /// <summary>
    /// The version as a tool's work reads it, with its blueprint. Null when either one no longer exists. A check and an
    /// inspect read the same shape, so neither can disagree with that work about what it would have fetched.
    /// </summary>
    public static async Task<(IGetBlueprintVersionForToolWork_BlueprintByVersion Blueprint,
        IGetBlueprintVersionForToolWork_BlueprintByVersion_Versions Version)?> ReadVersionAsync(
        this IOrchestratorInternalClient orchestrator,
        Guid versionId,
        CancellationToken ct)
    {
        var read = await orchestrator.GetBlueprintVersionForToolWork.ExecuteAsync(versionId, ct);
        read.EnsureNoErrors();

        var blueprint = read.Data?.BlueprintByVersion;
        var version = blueprint?.Versions.FirstOrDefault(candidate => candidate.Id == versionId);

        return blueprint is null || version is null ? null : (blueprint, version);
    }

    /// <summary>
    /// The tool that builds the slot level when <paramref name="slot"/> is true, else the version's own tool. Null for
    /// a slot level that the version does not have. Only an environment blueprint's version can have a slot level.
    /// </summary>
    public static IBlueprintToolFields? At(
        IGetBlueprintVersionForToolWork_BlueprintByVersion_Versions version, bool slot) =>
        slot ? (version as ISlotToolFields)?.SlotTool : version.Tool;

    /// <summary>
    /// Whether a level that the API names is an environment blueprint's slot level. It is not when the level is the
    /// foundation, or when it belongs to a workload's version, which has no levels.
    /// </summary>
    public static bool IsSlot(string? level) => level == SlotLevel;

    /// <summary>
    /// The type of tool that applies a level. Every level names one. For a slot it is the slot level's tool, else the
    /// version's own tool.
    /// </summary>
    public static BlueprintToolType TypeAt(
        IGetBlueprintVersionForToolWork_BlueprintByVersion_Versions version, bool slot) =>
        (At(version, slot) ?? version.Tool).Type;

    /// <summary>
    /// Where the level's artifact is fetched from, with credentials issued against the version. Null when the level
    /// names no source.
    /// </summary>
    public static ArtifactCoordinate? SourceAt(
        IGetBlueprintVersionForToolWork_BlueprintByVersion_Versions version, bool slot) =>
        At(version, slot)?.Source is { } source ? Coordinate(source, version.Id, slot) : null;

    /// <summary>
    /// A source as the Worker fetches it. This is the one place where a source's type is read into a coordinate. The
    /// coordinate's location is the repository or the registry, and its reference is the git ref or the tag.
    /// </summary>
    public static ArtifactCoordinate Coordinate(IArtifactSource source, Guid versionId, bool slotLevel) => source switch
    {
        IArtifactOciSource oci => new(source.Type, oci.Registry, oci.Package, oci.Tag, source.Digest, source.Path,
            versionId, slotLevel),
        IArtifactGitSource git => new(source.Type, git.Url, null, git.Ref, source.Digest, source.Path, versionId, slotLevel),
        _ => throw new InvalidOperationException($"{Article.CapitalBefore(source.Type)} source is not one the Worker fetches.")
    };

    /// <summary>
    /// A coordinate in the shape that the Orchestrator's commands take back: only the member for its type is set.
    /// </summary>
    public static BlueprintArtifactSourceInput Input(ArtifactCoordinate source) => IsOci(source)
        ? new BlueprintArtifactSourceInput
        {
            Oci = new OciSourceInput
            {
                Registry = source.Location,
                Package = source.Package ?? string.Empty,
                Tag = source.Reference,
                Path = source.Path,
                Digest = source.Digest
            }
        }
        : new BlueprintArtifactSourceInput
        {
            Git = new GitSourceInput { Url = source.Location, Ref = source.Reference, Path = source.Path, Digest = source.Digest }
        };

    /// <summary>Whether a coordinate is an OCI artifact's, rather than a git repository's.</summary>
    public static bool IsOci(ArtifactCoordinate source) =>
        string.Equals(source.SourceType, "Oci", StringComparison.OrdinalIgnoreCase);
}
