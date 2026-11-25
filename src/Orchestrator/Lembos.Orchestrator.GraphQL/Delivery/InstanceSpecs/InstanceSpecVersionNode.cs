using DispatchR;
using Lembos.Core.Authorization;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Delivery.InstanceSpecs;

[ObjectType<InstanceSpecVersionDto>]
public static partial class InstanceSpecVersionNode
{
    /// <summary>
    /// The status of each section of a draft, and so whether it can be published. Publishing refuses on the same
    /// reading (ADR017). Null for a version that is not a draft.
    /// </summary>
    /// <remarks>
    /// Per version rather than batched: a page reads it only for the draft it shows.
    /// </remarks>
    [Operation<GetInstanceSpecVersionReadinessQuery>]
    public static async Task<IReadOnlyList<ReadinessSectionDto>?> GetReadinessAsync(
        [Parent] InstanceSpecVersionDto version,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        version.Status != VersionStatus.Draft
            ? null
            : await mediator.SendAsync<GetInstanceSpecVersionReadinessQuery, IReadOnlyList<ReadinessSectionDto>?>(
                new GetInstanceSpecVersionReadinessQuery(version.InstanceSpecId, version.Id), cancellationToken);

    /// <summary>
    /// The environments a draft places in whose slots are not built yet, where a release would wait. The page offers to
    /// leave each out of the version. Empty for a version that is not a draft.
    /// </summary>
    [Operation<GetInstanceSpecVersionUnbuiltQuery>]
    public static async Task<IReadOnlyList<UnbuiltPlacementDto>> GetUnbuiltAsync(
        [Parent] InstanceSpecVersionDto version,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        version.Status != VersionStatus.Draft
            ? []
            : await mediator.SendAsync<GetInstanceSpecVersionUnbuiltQuery, IReadOnlyList<UnbuiltPlacementDto>>(
                new GetInstanceSpecVersionUnbuiltQuery(version.InstanceSpecId, version.Id), cancellationToken);

    /// <summary>
    /// What this version leaves: the placements of its subject that are deployed where this version no longer names,
    /// and what its release does about each (ADR005). Read for a draft and for the version in force. Empty for any
    /// other version.
    /// </summary>
    [Operation<GetInstanceSpecVersionDeparturesQuery>]
    public static async Task<IReadOnlyList<SpecDepartureDto>> GetDeparturesAsync(
        [Parent] InstanceSpecVersionDto version,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        version.Status != VersionStatus.Draft && !version.IsEffective
            ? []
            : await mediator.SendAsync<GetInstanceSpecVersionDeparturesQuery, IReadOnlyList<SpecDepartureDto>>(
                new GetInstanceSpecVersionDeparturesQuery(version.InstanceSpecId, version.Id), cancellationToken);

    /// <summary>How many placements have a current deployment made from this version.</summary>
    [FieldPermission(PermissionNames.DeliveryWorkloadInstancesRead)]
    public static async Task<int> GetRunningInAsync(
        [Parent] InstanceSpecVersionDto version,
        IPlacementsRunningSpecVersionDataLoader placementsRunning,
        CancellationToken cancellationToken) =>
        await placementsRunning.LoadAsync(version.Id, cancellationToken);
}
