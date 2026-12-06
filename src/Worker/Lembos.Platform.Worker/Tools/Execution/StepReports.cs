using Lembos.Core.Automation;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// What a step reports as it ends, beyond having been done: what a plan or a diff found, or what an instance published.
/// </summary>
/// <remarks>
/// One type per report, because each report is recorded by its own mutation. An instance step group's step recorder
/// picks the mutation by the report it is given (ADR012).
/// </remarks>
public abstract record StepReport;

/// <summary>
/// What a plan found: whether applying it would change anything, and how much, where the tool counted.
/// </summary>
/// <param name="HasChanges">
/// The tool's own answer. No count can replace it, because outputs that would change are changes too.
/// </param>
/// <param name="Add">How many objects applying would create; null where the tool did not say.</param>
/// <param name="Change">How many it would update in place.</param>
/// <param name="Destroy">
/// How many it would destroy. A replacement counts once here and once in <paramref name="Add"/>.
/// </param>
/// <param name="Fingerprint">
/// One digest of every change the plan holds. An instance step group's apply half plans again and applies only a plan
/// with the approved plan's fingerprint (ADR012). Null where the plan could not be read.
/// </param>
/// <param name="Changes">
/// Each resource it would act on, sorted by address, at most <see cref="PlannedChangeList.MaxListed"/>. Null where the
/// plan could not be read resource by resource.
/// </param>
/// <param name="Omitted">How many more it would act on than <paramref name="Changes"/> names.</param>
public sealed record PlanFindings(
    bool HasChanges,
    int? Add,
    int? Change,
    int? Destroy,
    string? Fingerprint = null,
    IReadOnlyList<PlannedChange>? Changes = null,
    int Omitted = 0) : StepReport;

/// <summary>
/// The plan or diff an apply half made again, as it asks the Orchestrator to start the change: its fingerprint, and what
/// it would act on, so that what is left after an interrupted try can be applied under its approval (ADR012).
/// </summary>
/// <param name="Changes">As the plan step lists them; null where the plan could not be read resource by resource.</param>
/// <param name="Omitted">How many more it would act on than <paramref name="Changes"/> names.</param>
public sealed record PlannedAgain(string Fingerprint, IReadOnlyList<PlannedChange>? Changes, int Omitted);

/// <summary>
/// What comparing a chart's rendered manifest with what is installed found, for an instance step group's diff step.
/// </summary>
/// <param name="HasChanges">Whether the two manifests differ, as the diff a reader approves says.</param>
/// <param name="ObjectsChanged">How many Kubernetes objects are added, changed or removed.</param>
/// <param name="Fingerprint">
/// One digest of the difference. The apply half compares again and upgrades only when it has the approved diff's
/// fingerprint (ADR012).
/// </param>
/// <param name="Changes">
/// Each object it would add, change or remove, sorted, at most <see cref="PlannedChangeList.MaxListed"/>.
/// </param>
/// <param name="Omitted">How many more objects change than <paramref name="Changes"/> names.</param>
public sealed record DiffFindings(
    bool HasChanges,
    int ObjectsChanged,
    string Fingerprint,
    IReadOnlyList<PlannedChange>? Changes = null,
    int Omitted = 0) : StepReport;

/// <summary>
/// What a drift check found at an instance: each resource that changed or is gone since the tool last applied, and
/// each resource that is still as the tool left it. Both are sorted by address, with at most
/// <see cref="PlannedChangeList.MaxListed"/> of each.
/// </summary>
/// <param name="Omitted">How many more were found than <paramref name="Drifted"/> names.</param>
/// <param name="Unchanged">Each resource found as the tool left it, sorted by address, with what it holds.</param>
/// <param name="UnchangedOmitted">How many more were found unchanged than <paramref name="Unchanged"/> names.</param>
public sealed record DriftFindings(
    IReadOnlyList<DriftedResource> Drifted,
    int Omitted = 0,
    IReadOnlyList<UnchangedResource>? Unchanged = null,
    int UnchangedOmitted = 0) : StepReport
{
    /// <summary>
    /// What was found, in the shape a report keeps. Each list is sorted by address and is no longer than
    /// <see cref="PlannedChangeList.MaxListed"/>. Each drifted resource has no more than
    /// <see cref="PlannedChangeList.MaxAttributes"/> attributes. Values are kept until together they come to
    /// <see cref="PlannedChangeList.MaxValuesInAll"/>. The values of what drifted are kept first, because that is what
    /// a reader reads.
    /// </summary>
    public static DriftFindings Bounded(IEnumerable<DriftedResource> drifted, IEnumerable<UnchangedResource>? unchanged = null)
    {
        var sortedDrifted = drifted.OrderBy(resource => resource.Address, StringComparer.Ordinal).ToList();
        var sortedUnchanged = (unchanged ?? []).OrderBy(resource => resource.Address, StringComparer.Ordinal).ToList();
        var kept = 0;

        bool Keeps(params string?[] sides)
        {
            var size = sides.Sum(side => side?.Length ?? 0);

            if (kept + size > PlannedChangeList.MaxValuesInAll)
                return false;

            kept += size;
            return true;
        }

        List<DriftedResource> listedDrifted = [];

        foreach (var resource in sortedDrifted.Take(PlannedChangeList.MaxListed))
        {
            var keepsValues = Keeps(resource.Before, resource.After);

            listedDrifted.Add(resource with
            {
                Attributes = [.. resource.Attributes.Take(PlannedChangeList.MaxAttributes)],
                Before = keepsValues ? resource.Before : null,
                After = keepsValues ? resource.After : null
            });
        }

        List<UnchangedResource> listedUnchanged =
        [
            .. sortedUnchanged.Take(PlannedChangeList.MaxListed)
                .Select(resource => Keeps(resource.Values, resource.Before) ? resource : resource with { Values = null, Before = null })
        ];

        return new DriftFindings(
            listedDrifted, Math.Max(0, sortedDrifted.Count - PlannedChangeList.MaxListed),
            listedUnchanged, Math.Max(0, sortedUnchanged.Count - PlannedChangeList.MaxListed));
    }
}

/// <summary>
/// One resource that a drift check found as the tool left it. The exception is what the blueprint version's rules leave
/// out, where <paramref name="LeftOut"/> names any: that is shown and not counted.
/// </summary>
/// <param name="Values">
/// What it holds, as one JSON object by attribute name. Null where it is longer than
/// <see cref="PlannedChangeList.MaxValues"/>.
/// </param>
/// <param name="Sensitive">
/// The attributes that the tool marks sensitive. Their values are not in <paramref name="Values"/>.
/// </param>
/// <param name="Kubernetes">For an object a chart's release installed, what names it.</param>
/// <param name="Before">
/// What the tool left, in the same form, where something that a rule leaves out changed. Null otherwise.
/// </param>
/// <param name="LeftOut">What changed that a rule of the blueprint version leaves out; none where nothing did.</param>
public sealed record UnchangedResource(
    string Address,
    string? Values = null,
    IReadOnlyList<string>? Sensitive = null,
    KubernetesObject? Kubernetes = null,
    string? Before = null,
    IReadOnlyList<LeftOutChange>? LeftOut = null);

/// <summary>
/// A change that a drift check found and did not count: a rule of the blueprint version leaves it out, or it is read
/// only.
/// </summary>
/// <param name="Path">What changed, as the rule names it: <c>desired_capacity</c>, <c>/spec/replicas</c>.</param>
/// <param name="Rule">
/// What it applies to, as a report names it: <c>every aws_autoscaling_group</c>, <c>Deployment 'web'</c>.
/// </param>
/// <param name="ReadOnly">
/// Whether it is left out because it is read only: the provider sets it and no configuration can, such as
/// <c>latest_restorable_time</c>, so no apply would change it back. False where a rule of the blueprint version leaves it
/// out.
/// </param>
public sealed record LeftOutChange(string Path, string Rule, bool ReadOnly = false);

/// <summary>One resource a drift check found changed outside the tool, as the tool reported it.</summary>
/// <param name="Attributes">
/// The names of the attributes, or the paths of the fields, that are not what the tool left, sorted.
/// </param>
/// <param name="Before">
/// What the state held, as one JSON object by name. It is every attribute of the resource, the changed ones included.
/// Where the whole is longer than <see cref="PlannedChangeList.MaxValues"/>, it is only the attributes that changed.
/// For a chart's object, it is the whole object as its release applies it. Null where even that is too long, and for
/// an extra object.
/// </param>
/// <param name="After">What was found now, in the same form. Null for a resource that is gone.</param>
/// <param name="Sensitive">The attributes that the tool marks sensitive. Their values are in neither side.</param>
/// <param name="Kubernetes">For an object a chart's release installed, what names it.</param>
/// <param name="LeftOut">
/// What else changed that a rule of the blueprint version leaves out: shown in both sides, and not in
/// <paramref name="Attributes"/>. None where nothing did.
/// </param>
public sealed record DriftedResource(
    string Address,
    DriftChange Change,
    IReadOnlyList<string> Attributes,
    string? Before = null,
    string? After = null,
    IReadOnlyList<string>? Sensitive = null,
    KubernetesObject? Kubernetes = null,
    IReadOnlyList<LeftOutChange>? LeftOut = null);

/// <summary>One thing a plan or a diff would act on, and what it would do to it.</summary>
/// <param name="Address">A Terraform resource's address, or a Kubernetes object as <c>namespace/Kind/name</c>.</param>
/// <param name="Kubernetes">For a Kubernetes object, what names it: its API version, kind, namespace and name.</param>
public sealed record PlannedChange(string Address, ChangeAction Action, KubernetesObject? Kubernetes = null)
{
    /// <summary>
    /// <paramref name="changes"/> in the shape a report keeps them. They are sorted by address, so two plans of the
    /// same changes list them in the same order. No more than <see cref="PlannedChangeList.MaxListed"/> are listed,
    /// with how many more there are.
    /// </summary>
    public static (IReadOnlyList<PlannedChange> Listed, int Omitted) Bounded(IEnumerable<PlannedChange> changes)
    {
        var sorted = changes.OrderBy(change => change.Address, StringComparer.Ordinal).ToList();

        return ([.. sorted.Take(PlannedChangeList.MaxListed)], Math.Max(0, sorted.Count - PlannedChangeList.MaxListed));
    }
}

/// <summary>
/// What an apply or a destroy did to each resource that its plan named, as the tool reported them one by one. It is
/// for the step that changes the instance, whether the change went through or failed part of the way.
/// </summary>
/// <param name="Changes">
/// Each resource that the plan named, sorted, with how its change ended. Null where the plan named none.
/// </param>
/// <param name="Omitted">How many more the plan acted on than <paramref name="Changes"/> names.</param>
public sealed record AppliedFindings(IReadOnlyList<AppliedChange>? Changes, int Omitted) : StepReport
{
    /// <summary>
    /// What an upgrade or an uninstall did to each object the approved difference named: done where Helm finished, and
    /// unfinished where it failed, since Helm does not say object by object how far it got.
    /// </summary>
    public static AppliedFindings Of(DiffFindings difference, bool succeeded) =>
        new(
            difference.Changes?
                .Select(change => new AppliedChange(
                    change.Address, change.Action, succeeded ? ChangeOutcome.Done : ChangeOutcome.Unfinished, null,
                    change.Kubernetes))
                .ToList(),
            difference.Omitted);
}

/// <summary>
/// What the step that changes an instance did to one resource or object, and how long the tool took over it.
/// </summary>
/// <param name="Seconds">
/// How long the tool took over it, where the tool said. For a replacement, its two halves are added together.
/// </param>
/// <param name="Kubernetes">For a Kubernetes object, what names it.</param>
/// <param name="Error">What went wrong with it, where the tool tied an error to it.</param>
/// <param name="ExistingId">
/// The ID of what already stands at its address outside the state, where the tool's error names one. A retry may adopt
/// it (ADR012).
/// </param>
public sealed record AppliedChange(
    string Address, ChangeAction Action, ChangeOutcome Outcome, int? Seconds, KubernetesObject? Kubernetes = null,
    string? Error = null, string? ExistingId = null);

/// <summary>A Kubernetes object, as a chart renders it.</summary>
/// <param name="ApiVersion">Its <c>apiVersion</c>, such as <c>apps/v1</c>; null where the manifest gives none.</param>
/// <param name="Namespace">Null for an object that names no namespace.</param>
public sealed record KubernetesObject(string? ApiVersion, string Kind, string? Namespace, string Name);

/// <summary>
/// What an instance step group published, as the record takes it, and which outputs its module marked sensitive.
/// </summary>
/// <remarks>The group's reading step reports it as it ends.</remarks>
/// <param name="Json">
/// A JSON object from name to value. Null where the work reports no outputs of its own, as for a chart. A chart's
/// outputs come from its level's mappings.
/// </param>
/// <param name="Standing">
/// What stands once the work has ended, as its tool recorded it: each resource of a module's state, or each object of a
/// chart's release. Sorted by address, with what each one holds. Null where it could not be read.
/// </param>
/// <param name="StandingOmitted">How many more stand than <paramref name="Standing"/> names.</param>
/// <param name="Types">
/// Each output's type as its tool reported it, as JSON Schema by name; null where it reports none, as a chart does.
/// </param>
public sealed record OutputFindings(
    string? Json,
    IReadOnlyList<string> Sensitive,
    IReadOnlyList<StandingResource>? Standing = null,
    int StandingOmitted = 0,
    IReadOnlyDictionary<string, string>? Types = null) : StepReport
{
    public static readonly OutputFindings None = new(null, []);
}

/// <summary>One resource or object a deployment left standing, as its tool recorded it.</summary>
/// <param name="Address">A Terraform resource's address, or a Kubernetes object as <c>namespace/Kind/name</c>.</param>
/// <param name="Values">
/// What it holds, as one JSON object; null where it is longer than <see cref="PlannedChangeList.MaxValues"/>.
/// </param>
/// <param name="Sensitive">
/// The attributes that the tool marks sensitive, or a Secret's value paths. Their values are not in
/// <paramref name="Values"/>.
/// </param>
/// <param name="Kubernetes">For an object a chart's release installed, what names it.</param>
public sealed record StandingResource(
    string Address, string? Values = null, IReadOnlyList<string>? Sensitive = null, KubernetesObject? Kubernetes = null)
{
    /// <summary>
    /// <paramref name="resources"/> as a report keeps them: sorted by address, no more than
    /// <see cref="PlannedChangeList.MaxListed"/>, and values kept until they come to
    /// <see cref="PlannedChangeList.MaxValuesInAll"/> together, with how many more stand.
    /// </summary>
    public static (IReadOnlyList<StandingResource> Listed, int Omitted) Bounded(IEnumerable<StandingResource> resources)
    {
        var sorted = resources.OrderBy(resource => resource.Address, StringComparer.Ordinal).ToList();
        var kept = 0;
        List<StandingResource> listed = [];

        foreach (var resource in sorted.Take(PlannedChangeList.MaxListed))
        {
            var size = resource.Values?.Length ?? 0;
            var keeps = kept + size <= PlannedChangeList.MaxValuesInAll;

            kept += keeps ? size : 0;
            listed.Add(keeps ? resource : resource with { Values = null });
        }

        return (listed, Math.Max(0, sorted.Count - PlannedChangeList.MaxListed));
    }
}
