using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;

namespace Lembos.Portal.Components.Platform.Blueprints;

/// <summary>
/// What the Portal shows and asks for one type of source: its name, the draft that a sheet edits, and its fields.
/// </summary>
internal sealed record SourceTypeDescriptor(string Type, string Label, Func<SourceDraft> NewDraft, Type Fields);

/// <summary>
/// The types of source that a level's artifact can be fetched from. Each one is looked up by the type name of a source.
/// </summary>
internal static class BlueprintSourceTypes
{
    public const string Git = "Git";
    public const string Oci = "Oci";

    public static IReadOnlyList<SourceTypeDescriptor> All { get; } =
    [
        new(Git, "Git repository", () => new GitSourceDraft(), typeof(GitSourceFields)),
        new(Oci, "OCI registry", () => new OciSourceDraft(), typeof(OciSourceFields))
    ];

    public static SourceTypeDescriptor Of(string type) =>
        All.FirstOrDefault(descriptor => string.Equals(descriptor.Type, type, StringComparison.OrdinalIgnoreCase)) ?? All[0];

    /// <summary>What a source is fetched at: a repository's ref, or an image's tag.</summary>
    public static string? At(IBlueprintSource source) => source switch
    {
        IGitSourceFields git => git.Ref,
        IOciSourceFields oci => oci.Tag,
        _ => null
    };

    /// <summary>
    /// A source as one short line: where it is, then what it is fetched at, for example <c>ghcr.io/acme/web#1.4.0</c>.
    /// </summary>
    public static string Coordinate(IBlueprintSource source) =>
        At(source) is { } at ? $"{source.Address}#{at}" : source.Address;
}
