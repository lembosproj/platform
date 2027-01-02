using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

/// <summary>
/// What a spec version leaves: the placements of its subject still standing in places that its intent no longer
/// names, and what the release of the version does about each one (ADR005).
/// </summary>
/// <remarks>
/// The draft, the release and the release's advance all use this one reading, so what the author was told is what
/// happens. The draft shows it as a warning before publishing. The release draws it as its leaving stages. The
/// release's advance acts on it. A version that places nowhere has no departures: publishing it runs nothing until a
/// version says where to place.
/// </remarks>
internal static class ReleaseDepartureResolver
{
    internal static async ValueTask<IReadOnlyList<ReleaseDeparture>> OfVersionAsync(
        InstanceSpec spec,
        InstanceSpecVersion version,
        ReleaseGraph? path,
        IWorkloadInstanceReader workloadInstances,
        IInstanceSpecReader specs,
        IEnvironmentReader environments,
        IComponentReader components,
        IStateFileReader stateFiles,
        CancellationToken ct)
    {
        if (version.Intent is not { Entries.Count: > 0 } intent)
            return [];

        var standing = (await workloadInstances.GetBySubjectAsync(spec.SubjectRef, ct))
            .Where(instance => instance.Lifecycle is not (InstanceLifecycle.TearingDown or InstanceLifecycle.TornDown))
            .Where(instance => intent.EntryFor(instance.EnvironmentRef)?.Occupies(instance.SlotName) != true)
            .OrderBy(instance => instance.EnvironmentRef.Id)
            .ThenBy(instance => instance.SlotName, StringComparer.Ordinal)
            .ToList();

        var departures = new List<ReleaseDeparture>();
        var names = new Dictionary<Guid, string?>();

        foreach (var instance in standing)
        {
            var environmentId = instance.EnvironmentRef.Id;

            if (!names.TryGetValue(environmentId, out var name))
                names[environmentId] = name = (await environments.GetAsync(environmentId, ct))?.Name.ToString();

            // Still on the path: what is left here goes only once what replaces it stands.
            var afterStage = path?.Nodes.Any(node => node.EnvironmentRef == instance.EnvironmentRef) == true;
            var when = afterStage ? "once the release has reached it" : "as the release starts";

            departures.Add(spec.Type == InstanceSpecType.Resource
                ? await ResourceAsync(spec, instance, name, afterStage, when, workloadInstances, specs, components, stateFiles, ct)
                : new ReleaseDeparture(
                    spec.SubjectRef, instance.Id, environmentId, name, instance.SlotName,
                    ReleaseDepartureAction.Uninstall, $"Uninstalled by the release {when}.", afterStage));
        }

        return departures;
    }

    /// <summary>
    /// A resource goes only as its retention allows, and never while a component that depends on it still stands
    /// there (ADR005). A declaration that stopped mentioning the resource must not destroy data.
    /// </summary>
    private static async ValueTask<ReleaseDeparture> ResourceAsync(
        InstanceSpec spec,
        WorkloadInstance instance,
        string? environmentName,
        bool afterStage,
        string when,
        IWorkloadInstanceReader workloadInstances,
        IInstanceSpecReader specs,
        IComponentReader components,
        IStateFileReader stateFiles,
        CancellationToken ct)
    {
        var retention = await TeardownCheck.RetentionOfAsync(instance, specs, ct);

        ReleaseDeparture Departure(ReleaseDepartureAction action, string detail, TimeSpan? grace = null) => new(
            spec.SubjectRef, instance.Id, instance.EnvironmentRef.Id, environmentName, instance.SlotName,
            action, detail, afterStage, retention, grace);

        if (!retention.PermitsDecommission)
        {
            return Departure(ReleaseDepartureAction.Kept,
                "Kept: the retention of the spec version that placed it protects it. Publish a version whose retention "
                + "permits deletion and apply it there, then tear it down.");
        }

        var dependents = await TeardownCheck.DependentsStandingAsync(instance, workloadInstances, components, ct);

        if (dependents.Count > 0)
        {
            return Departure(ReleaseDepartureAction.Kept,
                $"Kept: {string.Join(", ", dependents)} still stand{(dependents.Count == 1 ? "s" : "")} there and "
                + $"depend{(dependents.Count == 1 ? "s" : "")} on it. Take them away first.");
        }

        var grace = instance.GraceBeforeDestroy(retention, await KeptState.HoldsNothingAsync(instance, stateFiles, ct));

        return Departure(ReleaseDepartureAction.Destroy,
            $"Destroyed by the release {when}"
            + (grace is { } wait ? $", after the {RetentionPolicy.GraceInWords(wait)} grace its retention declares" : "")
            + (retention.SnapshotBeforeDecommission ? ", snapshot first." : "."),
            grace);
    }
}
