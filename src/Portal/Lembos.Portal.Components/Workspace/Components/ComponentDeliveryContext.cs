using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Artifacts;
using Lembos.Portal.Components.Shared;
using MudBlazor;

namespace Lembos.Portal.Components.Workspace.Components;

/// <summary>
/// The developer's half of delivery for one component: its spec, where it is placed, and what it last rolled out.
/// </summary>
/// <remarks>
/// <b>What the tabs of the component page share, kept out of the page.</b> The page reads it with a second request
/// rather than a deeper selection on the component, because these are paged collections with their own totals and
/// read permissions. Once it is fetched, every tab reads the same facts from it. The band reads its figures, the
/// Versions tab the names of environments, and the Distribution tab its placements in promotion order. It is a
/// function of what the page fetched, so it can be tested without rendering the page.
/// </remarks>
/// <param name="component">The component itself, for its blueprint's version tags.</param>
/// <param name="spec">The spec, or null where none is declared.</param>
/// <param name="instances">Where it has been placed.</param>
/// <param name="admitted">Where the placement rules admit it, which is where environment names come from.</param>
/// <param name="stages">The stage vocabulary, in promotion order.</param>
/// <param name="placedTotal">
/// How many placements it has, as the server counts them. <paramref name="instances"/> is only a bounded page of them.
/// </param>
public sealed class ComponentDeliveryContext(
    IGetComponent_Component component,
    IGetComponentDelivery_Spec? spec,
    IReadOnlyList<IComponentPlacement> instances,
    IReadOnlyList<IGetComponentDelivery_Admitted> admitted,
    IReadOnlyList<IGetComponentDelivery_Stages> stages,
    int? placedTotal = null)
{
    public IGetComponent_Component Component => component;

    public IGetComponentDelivery_Spec? Spec => spec;

    public IReadOnlyList<IComponentPlacement> Instances => instances;

    // ── The spec ──

    /// <summary>
    /// The spec's versions, newest first — the order the rail reads them in.
    /// </summary>
    /// <remarks>
    /// Reversed rather than sorted, like every other version list in the Portal. The read store returns them ordered
    /// by tag. Sorting them again here would apply a version-string comparison that the aggregate does not promise.
    /// </remarks>
    public IReadOnlyList<IGetComponentDelivery_Spec_Versions> SpecVersions =>
        spec?.Versions?.Reverse().ToArray() ?? [];

    public IGetComponentDelivery_Spec_Versions? EffectiveVersion =>
        SpecVersions.FirstOrDefault(version => version.IsEffective);

    /// <summary>
    /// The departure for a placement that still exists but that the version in force no longer names. The next
    /// release removes the placement, or keeps it and says why (ADR005). Null when the version names the placement,
    /// or when no version is in force.
    /// </summary>
    public ISpecDepartureFields? Leaving(IComponentPlacement instance) =>
        EffectiveVersion?.Departures.FirstOrDefault(departure => departure.WorkloadInstanceId == instance.Id);

    /// <summary>The placements the version in force no longer names — what its next release takes away.</summary>
    public IReadOnlyList<IComponentPlacement> LeavingPlacements => [.. instances.Where(instance => Leaving(instance) is not null)];

    /// <summary>The graph the effective version froze, or null where it declared none.</summary>
    public IReleaseGraphFields? EffectiveGraph => EffectiveVersion?.ReleaseGraph;

    /// <summary>
    /// The tag of the blueprint version a spec version or a placement names.
    /// </summary>
    /// <remarks>
    /// A spec stores a reference, not a tag, on purpose: a tag is not an identity. So the delivery query can only
    /// report an id. This method looks the id up in the versions that the component's own blueprint already carries.
    /// It falls back to the id rather than to nothing, because a version that was removed since is still worth naming
    /// as precisely as the page can.
    /// </remarks>
    public string BlueprintVersionTag(Guid blueprintVersionId) =>
        component.Blueprint?.Versions?.FirstOrDefault(version => version.Id == blueprintVersionId)?.VersionTag
        ?? blueprintVersionId.ToString();

    /// <summary>
    /// The tag of a spec version, by id.
    /// </summary>
    /// <remarks>
    /// Null for a placement made before the spec was versioned, or for one that names a version that was removed
    /// since. The caller says this in words rather than printing the id, because nobody can use a GUID in a table
    /// column.
    /// </remarks>
    public string? SpecVersionTag(Guid? specVersionId) =>
        specVersionId is { } id ? SpecVersions.FirstOrDefault(version => version.Id == id)?.VersionTag : null;

    /// <summary>
    /// An environment's name, taken from any data on the page that already has it.
    /// </summary>
    /// <remarks>
    /// A graph node and an intent entry carry an environment id but no name. Null rather than the id when nothing
    /// here can find the name. Nobody can use a GUID under a node key, and the key itself is the author's own label
    /// for the same environment.
    /// </remarks>
    public string? EnvironmentName(Guid environmentId) =>
        admitted.FirstOrDefault(environment => environment.EnvironmentId == environmentId)?.EnvironmentName
        ?? instances.FirstOrDefault(instance => instance.EnvironmentId == environmentId)?.Environment?.QualifiedName;

    // ── Where it is placed ──

    /// <summary>
    /// Where a stage sits in promotion order, so placements sort from development to production.
    /// </summary>
    /// <remarks>
    /// Read from the server's vocabulary rather than ranked by name here. A stage the vocabulary does not know sorts
    /// after every stage it knows, so the known path reads first and an odd one waits at the end.
    /// </remarks>
    public int StageOrder(string? stage) =>
        stages.FirstOrDefault(candidate => string.Equals(candidate.Value, stage, StringComparison.OrdinalIgnoreCase))?.Order
        ?? int.MaxValue;

    /// <summary>Where it has been placed, a group per environment in promotion order, slots by name.</summary>
    public IReadOnlyList<IGrouping<Guid, IComponentPlacement>> PlacesByEnvironment => PlacesByEnvironmentOf(instances);

    /// <summary>
    /// The same order for any placements of the component, such as a page that the Distribution tab read past the
    /// first fifty.
    /// </summary>
    public IReadOnlyList<IGrouping<Guid, IComponentPlacement>> PlacesByEnvironmentOf(IEnumerable<IComponentPlacement> placements) =>
    [
        .. placements
            .OrderBy(instance => StageOrder(instance.Environment?.Stage))
            .ThenBy(instance => instance.Environment?.QualifiedName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(instance => instance.SlotName, StringComparer.OrdinalIgnoreCase)
            .GroupBy(instance => instance.EnvironmentId)
    ];

    /// <summary>
    /// The tone of a slot's edge, from the placement's standing: a warning where it drifted or is being torn down,
    /// information where work is under way, it is out of date or nothing has reported, and quiet otherwise.
    /// </summary>
    /// <remarks>
    /// A slot with nothing to report gets no colour: colouring the ordinary case lights up a healthy component, and the
    /// one wrong box is no longer easy to see. Drift is a warning, never an error: someone changed what is deployed
    /// outside Lembos, and nothing failed (ADR017).
    /// </remarks>
    public static string PlacementTone(IComponentPlacement instance) =>
        InstanceStandingPresentation.Color(instance.Standing.Status) switch
        {
            Color.Warning => "warning",
            Color.Info => "info",
            _ => "quiet"
        };

    /// <summary>
    /// The artifact actually running, when it is not the one this placement asks for.
    /// </summary>
    /// <remarks>
    /// Null in the ordinary case, on purpose. A mark that shows when desired and observed agree lights up every box
    /// on a healthy component, and people stop reading it. Null too when nothing has reported: an unobserved
    /// placement is not a placement that runs the wrong artifact.
    /// </remarks>
    public static string? ArtifactDrift(IComponentPlacement instance) =>
        instance.Observed.Artifact is { } running && running.Id != instance.Desired.ArtifactId
            ? ArtifactNames.Of(running.Tag, running.Digest)
            : null;

    // ── The band ──

    /// <summary>The tag of the spec version in force, or a short reason why there is none.</summary>
    /// <remarks>
    /// Three outcomes, not two. No spec at all and a spec whose versions are all drafts are different situations
    /// with different next steps: write one, or publish the one you have. Showing "none" for both sends half the
    /// readers to the wrong place.
    /// </remarks>
    public string SpecFigure =>
        EffectiveVersion?.VersionTag ?? (SpecVersions.Count == 0 ? "none yet" : "nothing published");

    public string? SpecNote => SpecVersions.Count switch
    {
        0 => null,
        1 => "1 version",
        var count => $"{count} versions"
    };

    public int DriftedCount => instances.Count(instance => instance.HasDrifted);

    /// <summary>Every placement, as the server counts them, not only the rows fetched.</summary>
    public int PlacedCount => placedTotal ?? instances.Count;

    public string PlacedFigure => PlacedCount switch
    {
        0 => "nowhere",
        1 => "1 slot",
        var count => $"{count} slots"
    };

    /// <summary>
    /// What is worth knowing about the placements beyond how many there are.
    /// </summary>
    /// <remarks>
    /// Problems come first: a placement past a drain's deadline, then one that must leave a draining slot, then
    /// drift. "Nothing reported" shows only when it is true of all placements. A mark that shows on a component with
    /// one unobserved slot out of six reports the ordinary case as an exception.
    /// </remarks>
    public string? PlacedNote =>
        instances.Count == 0 ? "nothing is installed until a rollout"
        : OverdueCount > 0 ? $"{OverdueCount} past a drain's deadline"
        : MustLeaveCount > 0 ? $"{MustLeaveCount} must leave a draining slot"
        : DriftedCount > 0 ? $"{DriftedCount} drifted"
        : instances.All(instance => instance.AwaitingFirstObservation) ? "nothing reported yet"
        : null;

    /// <summary>
    /// A placement past its drain's deadline shows in the error colour. One that must leave, or that drifted, shows
    /// in amber.
    /// </summary>
    public Color PlacedTone =>
        OverdueCount > 0 ? Color.Error
        : MustLeaveCount > 0 || DriftedCount > 0 ? Color.Warning
        : Color.Default;

    /// <summary>
    /// How many placements are in a slot that is draining. The owner must move each one, and the note shows them
    /// before drift.
    /// </summary>
    public int MustLeaveCount => instances.Count(instance => instance.MustLeave);

    /// <summary>
    /// How many of those are past the drain's deadline, as the server works it out. The note shows them before the
    /// rest.
    /// </summary>
    public int OverdueCount => instances.Count(instance => instance.IsOverdue);

    /// <summary>
    /// The newest work at any of its placements, from each placement's last work as the server reports it.
    /// </summary>
    public IGroupExecutionSummaryFields? LatestRollout =>
        instances
            .Select(instance => instance.LatestGroupExecution)
            .OfType<IGroupExecutionSummaryFields>()
            .MaxBy(work => work.ReachedAt ?? work.EndedAt);

    public string LastRolloutFigure => LatestRollout is { } latest ? StatusPresentation.Label(latest.Status) : "never";

    public string? LastRolloutAge => LatestRollout?.ReachedAt is { } at ? RelativeTime.Ago(at) : null;

    /// <summary>
    /// A failure shows the figure in the error colour. Work that waits for somebody shows in amber. The rest is plain.
    /// </summary>
    public Color LastRolloutTone =>
        LatestRollout?.Status switch
        {
            StepStatus.Failed => Color.Error,
            StepStatus.Waiting => Color.Warning,
            _ => Color.Default
        };
}
