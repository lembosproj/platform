using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;

namespace Lembos.Orchestrator.Application.Delivery.InstanceSpecs;

/// <summary>
/// One place that a spec version leaves. It is a placement of the version's subject that exists in a place the
/// version no longer names, and what the version's release does about it (ADR005).
/// </summary>
/// <param name="Action"><c>Uninstall</c>, <c>Destroy</c> or <c>Kept</c>.</param>
/// <param name="AfterStage">
/// Whether the placement goes once the release has reached its environment, rather than as the release starts. It
/// waits because the version still runs in that environment, in other slots.
/// </param>
public sealed record SpecDepartureDto(
    Guid WorkloadInstanceId,
    Guid EnvironmentId,
    string? EnvironmentName,
    string SlotName,
    string Action,
    string Detail,
    bool AfterStage);

/// <summary>
/// What a spec version leaves. For a draft, it is what publishing and releasing the draft would take away. For the
/// version in force, it is what its next release takes away. Empty for any other version, because what is deployed
/// now is not measured against it.
/// </summary>
[RequiresPermission(PermissionNames.CatalogComponentsRead)]
public sealed record GetInstanceSpecVersionDeparturesQuery(Guid Id, Guid VersionId)
    : IQuery<GetInstanceSpecVersionDeparturesQuery, IReadOnlyList<SpecDepartureDto>>;

internal sealed class GetInstanceSpecVersionDeparturesQueryHandler(
    IInstanceSpecReader specs,
    IWorkloadInstanceReader workloadInstances,
    IEnvironmentReader environments,
    IComponentReader components,
    IStateFileReader stateFiles)
    : IRequestHandler<GetInstanceSpecVersionDeparturesQuery, ValueTask<IReadOnlyList<SpecDepartureDto>>>
{
    public async ValueTask<IReadOnlyList<SpecDepartureDto>> Handle(
        GetInstanceSpecVersionDeparturesQuery request,
        CancellationToken cancellationToken)
    {
        var spec = await specs.GetAsync(request.Id, cancellationToken)
                   ?? throw new NotFoundException(InstanceSpecHandlers.EntityType, request.Id);
        var version = spec.FindVersion(request.VersionId)
                      ?? throw new NotFoundException("Instance Spec Version", request.VersionId);

        if (version.Status != VersionStatus.Draft && spec.EffectiveVersion?.Id != version.Id)
            return [];

        var departures = await ReleaseDepartureResolver.OfVersionAsync(
            spec, version, await ReleasePathResolver.OfAsync(version, environments, cancellationToken),
            workloadInstances, specs, environments, components, stateFiles, cancellationToken);

        return
        [
            .. departures.Select(departure => new SpecDepartureDto(
                departure.WorkloadInstanceId,
                departure.EnvironmentId,
                departure.EnvironmentName,
                departure.SlotName,
                departure.Action.ToString(),
                departure.Detail,
                departure.AfterStage))
        ];
    }
}
