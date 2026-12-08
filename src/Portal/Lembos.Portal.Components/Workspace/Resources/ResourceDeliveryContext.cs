using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Workspace.Resources;

/// <summary>
/// What a resource's delivery tabs read: its spec, the placements that spec made, and the names they point at
/// (ADR005). The resource page's counterpart of <c>ComponentDeliveryContext</c>, read once and handed to each tab.
/// </summary>
public sealed class ResourceDeliveryContext(IGetResourceDeliveryResult data)
{
    public IGetResourceDelivery_Spec? Spec => data.Spec;

    /// <summary>Every version, newest first — the order the rail reads in.</summary>
    public IReadOnlyList<IGetResourceDelivery_Spec_Versions> Versions { get; } =
    [
        .. (data.Spec?.Versions ?? []).OrderByDescending(version => version.VersionTag, StringComparer.OrdinalIgnoreCase)
    ];

    /// <summary>The version in force, which is what applying the spec applies.</summary>
    public IGetResourceDelivery_Spec_Versions? InForce =>
        Versions.FirstOrDefault(version => version.IsEffective);

    /// <summary>
    /// What the version in force no longer names at a placement that still exists. Its next release removes the
    /// placement as its retention allows, or keeps it and says why (ADR005).
    /// </summary>
    public ISpecDepartureFields? Leaving(IResourcePlacement instance) =>
        InForce?.Departures.FirstOrDefault(departure => departure.WorkloadInstanceId == instance.Id);

    /// <summary>The placements the version in force no longer names.</summary>
    public IReadOnlyList<IResourcePlacement> LeavingPlacements => [.. Instances.Where(instance => Leaving(instance) is not null)];

    /// <summary>Where the resource is deployed, sorted by environment and then by slot.</summary>
    public IReadOnlyList<IResourcePlacement> Instances { get; } =
    [
        .. (data.Instances?.Nodes ?? [])
            .OrderBy(instance => instance.Environment?.QualifiedName, StringComparer.Ordinal)
            .ThenBy(instance => instance.SlotName, StringComparer.Ordinal)
    ];

    /// <summary>
    /// Every place the resource is deployed, as the server counts them. <see cref="Instances"/> is only a bounded page
    /// of them.
    /// </summary>
    public int PlacedCount => data.Instances?.TotalCount ?? Instances.Count;

    /// <summary>
    /// The blueprint, with the versions that a pin or a provenance names and the versions that a new draft is offered.
    /// </summary>
    public IGetResourceDelivery_Resource_Blueprint? Blueprint => data.Resource?.Blueprint;

    public string? EnvironmentName(Guid environmentId) =>
        data.EnvironmentsConnection?.Nodes?.FirstOrDefault(environment => environment.Id == environmentId)?.QualifiedName;

    public string? BlueprintVersionTag(Guid? versionId) =>
        versionId is { } id
            ? data.Resource?.Blueprint?.Versions.FirstOrDefault(version => version.Id == id)?.VersionTag ?? "unknown"
            : null;

    public string? SpecVersionTag(Guid? versionId) =>
        versionId is { } id ? Versions.FirstOrDefault(version => version.Id == id)?.VersionTag : null;

    /// <summary>Which declaration a placement follows: a spec version, or a run asked for by hand.</summary>
    public string From(IResourcePlacement instance) =>
        instance.Desired.InstanceSpecVersionId is { } versionId
            ? SpecVersionTag(versionId) is { } tag ? $"spec {tag}" : "a spec version"
            : "by hand";
}
