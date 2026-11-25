using System.Diagnostics.CodeAnalysis;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

/// <summary>
/// Everything a blueprint may name in a reference or a derivation. Both are closed sets, so a wrong reference is
/// refused when the version is published.
/// </summary>
/// <remarks>
/// Adding a name here is a platform change, because authors depend on every name once it is published. A slot's
/// dimensions and an environment's outputs are defined per destination. So a blueprint reads them only through the
/// <see cref="EnvironmentContract"/> handed to <see cref="For"/>, while spec and environment versions read any name
/// (see ADR014).
/// </remarks>
public static class ValueVocabulary
{
    internal const string ArtifactRoot = "artifact";
    internal const string EnvironmentOutputsRoot = "environment.outputs";

    /// <summary>
    /// <c>outputs.*</c>: the generating level's own outputs, which only a target generation reads
    /// (<see cref="TryResolveConnectionReference"/>). Not offered to parameters, because a parameter is read before its
    /// own blueprint has produced anything.
    /// </summary>
    internal const string OutputsRoot = "outputs";

    /// <summary>
    /// <c>values.*</c>: the tool step's resolved inputs, by a dotted path. Offered to an output mapping only, because a
    /// parameter cannot read the values it is part of.
    /// </summary>
    internal const string ValuesRoot = "values";

    /// <summary>
    /// The release a chart was installed as. Offered to an output mapping only, because the release is decided when the
    /// work is prepared, after every parameter is resolved.
    /// </summary>
    private static readonly HashSet<string> ReleaseNames = new(StringComparer.Ordinal)
    {
        "release.name",
        "release.namespace"
    };

    /// <summary>
    /// A slot's dimensions, by key. A spec or environment version reads any key. A blueprint reads only those its
    /// contract holds: the ones that the environment blueprints it runs on require of every slot.
    /// </summary>
    internal const string SlotDimensionsRoot = "environment.slot.dimensions";

    private static readonly HashSet<string> ArtifactNames = new(StringComparer.Ordinal)
    {
        "repository",
        "tag",
        "digest",
        "type"
    };

    /// <summary>
    /// Names in the resolution context, written as they are stored. Each is answered wherever its root is, never left
    /// empty, because a reference that may be null leaves a gap that the module's default fills silently.
    /// </summary>
    private static readonly HashSet<string> ContextNames = new(StringComparer.Ordinal)
    {
        // The subject being provisioned. A component blueprint has one, a resource blueprint has
        // the other, and neither has both — so a blueprint that names the wrong root is naming
        // something that will not be there, which is worth refusing rather than resolving to null.
        "component.name",
        "component.namespace",
        "component.qualifiedName",

        "resource.name",
        "resource.namespace",
        "resource.qualifiedName",

        "environment.name",
        "environment.namespace",
        "environment.qualifiedName",
        "environment.type",
        "environment.stage",

        "environment.slot.name",

        // A target states no region of its own: where work lands is a slot's dimension, which a blueprint
        // does not read, or an output of what was built there.
        "target.name",
        "target.provider",
        "target.type",

        // Whether a workload in this environment can be given an identity of its own — an IRSA role on
        // EKS, and its equivalent elsewhere. A capability of the target rather than a fact about the
        // cluster, which is what makes it readable from here: it is known before anything is built, while
        // the OIDC issuer it corresponds to is an attribute of a cluster that does not exist yet. A module
        // that had to work it out for itself could not, and an emulator is precisely the environment that
        // creates the cluster and publishes no issuer for it.
        "target.supportsWorkloadIdentity",

        // The spec version this is being resolved for. Its tag only: a spec carries no fixed
        // workload fields for a blueprint to read, because the schema is the contract and the spec
        // is what matches it.
        "spec.version",

        // Whether this work is a resource's teardown whose retention asks for a snapshot first (ADR005). True only
        // then. What takes the snapshot is the blueprint's business — a final snapshot on delete, say — so a
        // module wires its own parameter to this, and a teardown its retention asks a snapshot of is refused for a
        // blueprint that does not read it (ADR012).
        "retention.snapshotBeforeDestroy",

        // The instance's marks as a map of tags (ADR005), for a module whose provider tags nothing by itself: azurerm
        // takes no tags for every resource, so its module merges these into each resource's own.
        "instance.marks"
    };

    /// <summary>The named projections the platform performs. Kept very small on purpose.</summary>
    /// <remarks>
    /// A derivation is admitted only for a projection over a collection, which no reference or template can produce
    /// without loops. If an author could write it as a reference or a template, it is a default, not a derivation.
    /// Otherwise an expression language would grow one special case at a time.
    /// </remarks>
    private static readonly HashSet<string> DerivationNames = new(StringComparer.Ordinal)
    {
        // A slot's dimensions as a flat map, which is what makes a placement decision legible on
        // the substrate it placed something onto.
        "slotDimensions"
    };

    /// <summary>Every reference an author may write, in the form they write it. For editors and messages.</summary>
    public static IReadOnlyList<string> ReferenceNames { get; } =
    [
        .. ArtifactNames.Select(name => $"{ArtifactRoot}.{name}").Order(StringComparer.Ordinal),
        .. ContextNames.Order(StringComparer.Ordinal),
        $"{SlotDimensionsRoot}.<key>",
        $"{EnvironmentOutputsRoot}.<name>"
    ];

    public static IReadOnlyList<string> Derivations { get; } =
        [.. DerivationNames.Order(StringComparer.Ordinal)];

    public static bool IsDerivation(string? name) =>
        name is not null && DerivationNames.Contains(name);

    /// <summary>
    /// Resolves a written reference, such as <c>artifact.digest</c>, <c>environment.outputs.dbTier</c> or
    /// <c>environment.stage</c>, into its scope and scope-relative path. Otherwise it explains why it is not a name.
    /// </summary>
    public static bool TryResolveReference(
        string? written,
        [NotNullWhen(true)] out ValueReference? reference,
        [NotNullWhen(false)] out string? error)
    {
        reference = null;
        error = null;

        if (string.IsNullOrWhiteSpace(written))
        {
            error = "a reference cannot be empty";
            return false;
        }

        var path = written.Trim();

        if (path.StartsWith($"{ArtifactRoot}.", StringComparison.Ordinal))
        {
            var name = path[(ArtifactRoot.Length + 1)..];
            if (!ArtifactNames.Contains(name))
                return Unknown(path, out error);

            reference = new ArtifactReference(name);
            return true;
        }

        // The two open leaves share the `environment.` root with closed names, so they are matched first:
        // `environment.outputs.stage` is an output, not an unknown name.
        if (path.StartsWith($"{EnvironmentOutputsRoot}.", StringComparison.Ordinal))
        {
            return TryOpenLeaf(
                path, EnvironmentOutputsRoot, key => new EnvironmentOutputReference(key), out reference, out error);
        }

        if (path.StartsWith($"{SlotDimensionsRoot}.", StringComparison.Ordinal))
            return TryOpenLeaf(path, SlotDimensionsRoot, _ => new ContextReference(path), out reference, out error);

        if (ContextNames.Contains(path))
        {
            reference = new ContextReference(path);
            return true;
        }

        return Unknown(path, out error);
    }

    /// <summary>
    /// <see cref="TryResolveReference"/>, plus <c>outputs.*</c>, for a target generation's connection mapping.
    /// </summary>
    public static bool TryResolveConnectionReference(
        string? written,
        [NotNullWhen(true)] out ValueReference? reference,
        [NotNullWhen(false)] out string? error)
    {
        if (written?.Trim() is not { } path || !path.StartsWith($"{OutputsRoot}.", StringComparison.Ordinal))
            return TryResolveReference(written, out reference, out error);
        reference = null;
        return TryOpenLeaf(path, OutputsRoot, key => new LevelOutputReference(key), out reference, out error);

    }

    /// <summary>
    /// <see cref="TryResolveReference"/>, plus what an output mapping may read and a parameter may not: the tool
    /// step's resolved inputs as <c>values.&lt;path&gt;</c>, and the release a chart was installed as,
    /// <c>release.name</c> and <c>release.namespace</c> (ADR014).
    /// </summary>
    public static bool TryResolveOutputReference(
        string? written,
        [NotNullWhen(true)] out ValueReference? reference,
        [NotNullWhen(false)] out string? error)
    {
        reference = null;
        var path = written?.Trim();

        if (path is not null && path.StartsWith($"{ValuesRoot}.", StringComparison.Ordinal))
        {
            var valuePath = path[(ValuesRoot.Length + 1)..];

            // A path of plain segments: the members a chart's values document is made of. Brackets, wildcards
            // and filters are an expression language, which is what this vocabulary exists to refuse.
            if (valuePath.Split('.').Any(segment =>
                    segment.Length == 0 || !segment.All(character => char.IsLetterOrDigit(character) || character is '_' or '-')))
            {
                error = $"'{path}' is not a reference — '{ValuesRoot}.' takes a dotted path of plain names";
                return false;
            }

            reference = new ResolvedInputReference(valuePath);
            error = null;
            return true;
        }

        if (path is not null && ReleaseNames.Contains(path))
        {
            reference = new ContextReference(path);
            error = null;
            return true;
        }

        if (TryResolveReference(written, out reference, out error))
            return true;

        error = $"{error.TrimEnd('.')}, or for an output: {ValuesRoot}.<path>, "
                + string.Join(", ", ReleaseNames.Order(StringComparer.Ordinal))
                + ".";
        return false;
    }

    /// <summary>
    /// Pulls the <c>{{ … }}</c> holes out of a template, or explains the first hole that is not a reference. A template
    /// does substitution only, so this is a scan, not a parser.
    /// </summary>
    /// <remarks>
    /// Every template goes through this one scanner: a value's template and vault path, and an output's template and
    /// names. So a template is never accepted in one place and refused in another.
    /// </remarks>
    public static bool TryReadTemplateHoles(
        string? template,
        out List<ValueReference> holes,
        [NotNullWhen(false)] out string? error) =>
        TryReadTemplateHoles(template, forOutput: false, out holes, out error);

    /// <param name="forOutput">Whether the holes are read in an output mapping's vocabulary.</param>
    public static bool TryReadTemplateHoles(
        string? template,
        bool forOutput,
        out List<ValueReference> holes,
        [NotNullWhen(false)] out string? error)
    {
        holes = [];
        error = null;

        if (template is null)
        {
            error = "a template cannot be absent";
            return false;
        }

        var cursor = 0;

        while (cursor < template.Length)
        {
            var open = template.IndexOf("{{", cursor, StringComparison.Ordinal);
            if (open < 0)
                break;

            var close = template.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                error = $"template '{template}' opens a hole that is never closed";
                return false;
            }

            var written = template[(open + 2)..close].Trim();

            if (!(forOutput
                    ? TryResolveOutputReference(written, out var reference, out var why)
                    : TryResolveReference(written, out reference, out why)))
            {
                error = $"in template '{template}', {why}";
                return false;
            }

            holes.Add(reference);
            cursor = close + 2;
        }

        // A stray closing brace means the author wrote something they will read back as a hole.
        if (template.IndexOf("}}", cursor, StringComparison.Ordinal) >= 0)
        {
            error = $"template '{template}' closes a hole it never opened";
            return false;
        }

        return true;
    }

    /// <summary>
    /// A root whose leaf someone else defines: a slot's dimensions, an environment's outputs. The shape is checked
    /// here. The key is not, because the platform does not own it.
    /// </summary>
    /// <param name="read">Makes the reference from its key.</param>
    private static bool TryOpenLeaf(
        string path,
        string root,
        Func<string, ValueReference> read,
        [NotNullWhen(true)] out ValueReference? reference,
        [NotNullWhen(false)] out string? error)
    {
        reference = null;
        error = null;

        var key = path[(root.Length + 1)..];
        if (key.Length == 0 || key.Contains('.'))
        {
            error = $"'{path}' is not a reference — '{root}.' takes a single key, not a path";
            return false;
        }

        reference = read(key);
        return true;
    }

    // ── What a blueprint is offered ──

    /// <summary>
    /// The names that an input of a blueprint of <paramref name="type"/> may read at <paramref name="level"/>, each
    /// with what it reads and whether all work can answer it.
    /// </summary>
    /// <remarks>
    /// It is beside the sets it describes, so an editor's picker and a suggestion offer only what this file resolves
    /// and what <see cref="Offers"/> accepts when a row is written. A bulk action uses only names that are always
    /// resolvable. <c>spec.version</c> is not one, because work started by hand has none.
    /// </remarks>
    public static IReadOnlyList<VocabularyName> For(
        BlueprintType type,
        EnvironmentLevel? level,
        EnvironmentContract? contract = null) =>
    [
        .. Catalogue.Where(entry => entry.Applies(type, level)).Select(entry => entry.Name),
        .. SeesASlot(type, level)
            ? Derivations.Select(name => new VocabularyName(
                $"derived:{name}", "The slot's dimensions, as a flat map.", AlwaysResolvable: true))
            : [],
        .. ReadsThroughContract(type, level) && contract is not null
            ? contract.Dimensions.Select(dimension => new VocabularyName(
                $"{SlotDimensionsRoot}.{dimension.Name}",
                dimension.Description ?? "A dimension every slot carries where this version can land.",
                AlwaysResolvable: true))
            : [],
        .. ReadsThroughContract(type, level) && contract is not null
            ? contract.Outputs.Select(output => new VocabularyName(
                $"{EnvironmentOutputsRoot}.{output.Name}",
                output.Description ?? "Published by every environment blueprint this version runs on.",
                AlwaysResolvable: true))
            : []
    ];

    /// <summary>
    /// The names that an environment blueprint version's target generation at <paramref name="level"/> may read, as
    /// <see cref="TryResolveConnectionReference"/> writes them and <see cref="TargetGeneration"/> reads them.
    /// </summary>
    /// <remarks>
    /// On a foundation-level generation, the foundation's outputs are its own, offered once as <c>outputs.*</c>.
    /// </remarks>
    public static IReadOnlyList<VocabularyName> ForTargetGeneration(EnvironmentBlueprintVersion version, EnvironmentLevel level)
    {
        ArgumentNullException.ThrowIfNull(version);

        var slot = level == EnvironmentLevel.Slot;
        var foundation = EnvironmentContract.ForSlotLevel(version);

        return
        [
            .. version.OutputsAt(level).OrderBy(output => output.Name, StringComparer.Ordinal).Select(output => new VocabularyName(
                $"{OutputsRoot}.{output.Name}",
                output.Description ?? (slot ? "An output of the slot level." : "An output of the foundation."),
                AlwaysResolvable: true)),
            .. slot
                ? foundation.Outputs.Select(output => new VocabularyName(
                    $"{EnvironmentOutputsRoot}.{output.Name}", output.Description ?? "An output of the foundation.",
                    AlwaysResolvable: true))
                : [],
            .. Catalogue
                .Where(entry => GenerationContext.Contains(entry.Name.Name)
                                && (slot || !entry.Name.Name.StartsWith("environment.slot.", StringComparison.Ordinal)))
                .Select(entry => entry.Name),
            .. slot
                ? foundation.Dimensions.Select(dimension => new VocabularyName(
                    $"{SlotDimensionsRoot}.{dimension.Name}",
                    dimension.Description ?? "A dimension this version requires of every slot.",
                    AlwaysResolvable: true))
                : []
        ];
    }

    /// <summary>The environment's names that <see cref="TargetGeneration"/> resolves.</summary>
    private static readonly HashSet<string> GenerationContext = new(StringComparer.Ordinal)
    {
        "environment.name",
        "environment.namespace",
        "environment.qualifiedName",
        "environment.stage",
        "environment.slot.name"
    };

    /// <summary>
    /// Whether an input of a blueprint of <paramref name="type"/> at <paramref name="level"/> may read
    /// <paramref name="reference"/>: <see cref="For"/>, applied to one name.
    /// </summary>
    /// <remarks>
    /// For <c>environment.outputs.*</c> and <c>environment.slot.dimensions.*</c>, this checks only where they may be
    /// read: not on an environment blueprint's foundation. The contract says which names may be read, and
    /// <see cref="EnvironmentContract"/> says why one is missing.
    /// </remarks>
    public static bool Offers(BlueprintType type, EnvironmentLevel? level, ValueReference reference) =>
        reference is EnvironmentOutputReference || SlotDimensionKey(reference) is not null
            ? ReadsThroughContract(type, level)
            : For(type, level).Any(entry => string.Equals(entry.Name, reference.ToString(), StringComparison.Ordinal));

    /// <summary>
    /// Whether an input of a blueprint of <paramref name="type"/> may take derivation <paramref name="name"/>.
    /// </summary>
    public static bool OffersDerivation(BlueprintType type, EnvironmentLevel? level, string name) =>
        For(type, level).Any(entry => entry.Name == $"derived:{name}");

    /// <summary>
    /// Who reads an environment contract: what runs on an environment, and an environment's slot level, which is
    /// built on its foundation and in one slot.
    /// </summary>
    public static bool ReadsThroughContract(BlueprintType type, EnvironmentLevel? level) =>
        type != BlueprintType.Environment || level == EnvironmentLevel.Slot;

    /// <summary>
    /// Whether a level runs in one slot, and so may read it. That is every level except an environment blueprint's
    /// foundation, which is built once per environment and shared by every slot (ADR005). There, a slot's name would be
    /// whichever slot the provision happened to start from.
    /// </summary>
    public static bool SeesASlot(BlueprintType type, EnvironmentLevel? level) => ReadsThroughContract(type, level);

    /// <summary>The key a reference reads under <c>environment.slot.dimensions.</c>, or null for any other.</summary>
    public static string? SlotDimensionKey(ValueReference reference) =>
        reference is ContextReference { Name: var name } && name.StartsWith($"{SlotDimensionsRoot}.", StringComparison.Ordinal)
            ? name[(SlotDimensionsRoot.Length + 1)..]
            : null;

    private sealed record Entry(VocabularyName Name, Func<BlueprintType, EnvironmentLevel?, bool> Applies);

    private static bool Anywhere(BlueprintType type, EnvironmentLevel? level) => true;

    private static readonly Entry[] Catalogue =
    [
        Name("artifact.repository", "The repository of the artifact the release names.", always: true, Component),
        Name("artifact.tag", "The tag of the artifact the release names.", always: true, Component),
        Name("artifact.digest", "The digest of the artifact the release names.", always: true, Component),

        Name("component.name", "The component's name.", always: true, Component),
        Name("component.namespace", "The component's namespace.", always: true, Component),
        Name("component.qualifiedName", "The component's namespace and name.", always: true, Component),

        Name("resource.name", "The resource's name.", always: true, Resource),
        Name("resource.namespace", "The resource's namespace.", always: true, Resource),
        Name("resource.qualifiedName", "The resource's namespace and name.", always: true, Resource),

        Name("environment.name", "The environment's name.", always: true, Anywhere),
        Name("environment.namespace", "The environment's namespace.", always: true, Anywhere),
        Name("environment.qualifiedName", "The environment's namespace and name.", always: true, Anywhere),
        Name("environment.type", "The environment's type.", always: true, Anywhere),
        Name("environment.stage", "The environment's lifecycle stage.", always: true, Anywhere),

        Name("environment.slot.name", "The slot this is realised in.", always: true, SeesASlot),

        Name("target.name", "The execution target this runs against.", always: true, Anywhere),
        Name("target.provider", "The target's cloud or platform provider.", always: true, Anywhere),
        Name("target.type", "The target's type.", always: true, Anywhere),
        Name("target.supportsWorkloadIdentity",
            "Whether a workload here can be given an identity of its own.", always: true, Anywhere),

        Name("spec.version", "The tag of the spec version this was placed by — absent where nothing placed it.",
            always: false, (type, _) => type != BlueprintType.Environment),

        Name("retention.snapshotBeforeDestroy",
            "True on a teardown whose retention asks for a snapshot first.", always: true, Resource),

        Name("instance.marks",
            "The instance's marks, as tags: lembos-instance and lembos-instance-type. Merge them into the tags of what a module makes with azurerm.",
            always: true, Anywhere)
    ];

    private static bool Component(BlueprintType type, EnvironmentLevel? level) => type == BlueprintType.Component;

    private static bool Resource(BlueprintType type, EnvironmentLevel? level) => type == BlueprintType.Resource;

    private static Entry Name(string name, string description, bool always, Func<BlueprintType, EnvironmentLevel?, bool> applies) =>
        new(new VocabularyName(name, description, always), applies);

    private static bool Unknown(string path, out string error)
    {
        error =
            $"'{path}' is not a reference the platform can resolve. " +
            $"Available: {string.Join(", ", ReferenceNames)}.";
        return false;
    }
}

/// <summary>One name an author may write, what it reads, and whether all work can answer it.</summary>
/// <param name="Name">As written: <c>artifact.tag</c>, <c>environment.outputs.tier</c>.</param>
public sealed record VocabularyName(string Name, string Description, bool AlwaysResolvable);
