using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;

namespace Lembos.Platform.Worker.Tools.Helm.Workflows;

/// <summary>
/// Everything a Helm half of an instance step group needs, assembled by preparation: for a component rolled out as a
/// chart, or a resource installed as one.
/// </summary>
/// <remarks>
/// The helm counterpart of <c>TerraformWorkContext</c>, and deliberately not the same record. Terraform's work carries
/// a state backend and a list of outputs it must re-export. Helm's carries a release name, a namespace and a chart.
/// What they share is the work around them — <see cref="ToolWorkContext"/> — not the tool's inputs.
/// </remarks>
/// <param name="Release">
/// What the release is called, as the group's first step resolved it (ADR012). It is the Orchestrator's answer, and the
/// level's output mappings read it as <c>release.name</c>.
/// </param>
/// <param name="Namespace">
/// Where the release goes: the namespace that its execution target is. The environment blueprint's target generation
/// read it from what the slot built, and the group's first step resolved it.
/// </param>
/// <param name="TargetId">
/// The execution target the rollout was resolved to. A session is issued on it, and it answers with a
/// cluster credential, whether the target was registered or generated.
/// </param>
/// <param name="HelmVersion">The version the blueprint pins, fetched rather than assumed.</param>
/// <param name="Destroy">Whether this work takes the release away rather than installing it.</param>
/// <param name="ValuesJson">
/// The resolved values, written to a file for helm rather than passed as <c>--set</c> arguments: an
/// argument list is visible in a process listing, and a nested value cannot be spelled in one without
/// escaping that differs between shells.
/// </param>
/// <param name="DriftIgnores">
/// The fields a drift check does not count in the chart's objects, as its blueprint version says (ADR005). Null means
/// none.
/// </param>
/// <param name="Mark">
/// What every object the release installs is labelled with (ADR005). Null for work asked for before Lembos marked
/// objects, which renders without marks.
/// </param>
/// <param name="Redeploys">
/// Whether the version in force is redeployed. Its diff then counts what changed in the cluster too, so the upgrade puts
/// that back (ADR012).
/// </param>
public sealed record HelmWorkContext(
    ToolWork Work,
    string Release,
    string Namespace,
    string ChartName,
    string HelmVersion,
    Guid TargetId,
    ArtifactCoordinate Chart,
    string ValuesJson,
    bool Destroy = false,
    bool IsPreview = false,
    IReadOnlyList<ObjectDriftIgnore>? DriftIgnores = null,
    InstanceMark? Mark = null,
    IReadOnlyList<ObjectExtraction>? Extractions = null,
    bool Redeploys = false) : ToolWorkContext(Work, IsPreview, Destroy)
{
    internal override BlueprintToolType ToolType => BlueprintToolType.Helm;

    public override string TaskQueue => PlatformWorkflows.HelmExecutionQueue;
}

/// <summary>
/// One object a chart's extract output reads once the release is installed and its tests have passed. The Orchestrator
/// worked out its name and the path that the output walks.
/// </summary>
/// <param name="Output">The output it answers.</param>
/// <param name="Path">
/// The field as a JSONPath, for the transcript. <paramref name="Segments"/> is what is walked.
/// </param>
public sealed record ObjectExtraction(
    string Output, string ApiVersion, string Kind, string Name, string Path, IReadOnlyList<ObjectPathStep> Segments);

/// <summary>One step of a field's path: a member by name, or a list item by index.</summary>
public sealed record ObjectPathStep(string? Member, int? Index);

/// <summary>
/// Fields a chart's drift check does not count in one kind of object, or in one object, as its blueprint version says.
/// </summary>
/// <param name="Name">One object of that kind by name; every object of it where null.</param>
/// <param name="Paths">Each field as a JSON pointer into the object: <c>/spec/replicas</c>.</param>
public sealed record ObjectDriftIgnore(string Kind, string? Name, IReadOnlyList<string> Paths)
{
    /// <summary>Whether it is about the object of <paramref name="kind"/> called <paramref name="name"/>.</summary>
    public bool Covers(string kind, string name) =>
        string.Equals(Kind, kind, StringComparison.Ordinal) && (Name is null || string.Equals(Name, name, StringComparison.Ordinal));

    /// <summary>What it is about, as a report names it: <c>every Deployment</c>, <c>Deployment 'web'</c>.</summary>
    public string Said => Name is null ? $"every {Kind}" : $"{Kind} '{Name}'";
}
