using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Platform.Blueprints;

/// <summary>
/// Where a level's artifact lives, while a sheet edits it. The sheet then sends it as its type's member of the source
/// input. There is one class per type of source, and that type's fields component edits it.
/// </summary>
public abstract class SourceDraft
{
    /// <summary>
    /// The type of source. It is also the member of the input that the draft is sent as, and the name that the server
    /// reports its errors under.
    /// </summary>
    public abstract string Type { get; }

    /// <summary>A directory inside the artifact.</summary>
    public string? Path { get; set; }

    /// <summary>A digest pinned beside the ref or tag.</summary>
    public string? Digest { get; set; }

    /// <summary>Whether everything the type needs is filled in, so that the source can be checked.</summary>
    public abstract bool IsComplete { get; }

    public abstract BlueprintArtifactSourceInput ToInput();

    /// <summary>
    /// Fills the draft from a source that a level holds, or from a candidate that is still being checked.
    /// </summary>
    public virtual void Load(IBlueprintSource source) => (Path, Digest) = (source.Path, source.Digest);

    protected static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    protected static string Given(string? value) => Trimmed(value) ?? string.Empty;
}

public sealed class GitSourceDraft : SourceDraft
{
    public override string Type => BlueprintSourceTypes.Git;

    public string? Url { get; set; }
    public string? Ref { get; set; }

    public override bool IsComplete => Trimmed(Url) is not null && Trimmed(Ref) is not null;

    public override BlueprintArtifactSourceInput ToInput() => new()
    {
        Git = new GitSourceInput { Url = Given(Url), Ref = Given(Ref), Path = Trimmed(Path), Digest = Trimmed(Digest) }
    };

    public override void Load(IBlueprintSource source)
    {
        base.Load(source);

        if (source is IGitSourceFields git)
            (Url, Ref) = (git.Url, git.Ref);
    }
}

public sealed class OciSourceDraft : SourceDraft
{
    public override string Type => BlueprintSourceTypes.Oci;

    public string? Registry { get; set; }
    public string? Package { get; set; }
    public string? Tag { get; set; }

    public override bool IsComplete =>
        Trimmed(Registry) is not null && Trimmed(Package) is not null && Trimmed(Tag) is not null;

    public override BlueprintArtifactSourceInput ToInput() => new()
    {
        Oci = new OciSourceInput
        {
            Registry = Given(Registry),
            Package = Given(Package),
            Tag = Given(Tag),
            Path = Trimmed(Path),
            Digest = Trimmed(Digest)
        }
    };

    public override void Load(IBlueprintSource source)
    {
        base.Load(source);

        if (source is IOciSourceFields oci)
            (Registry, Package, Tag) = (oci.Registry, oci.Package, oci.Tag);
    }
}
