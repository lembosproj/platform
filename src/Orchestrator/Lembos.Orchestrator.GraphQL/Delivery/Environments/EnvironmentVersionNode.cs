using DispatchR;
using Lembos.Core.Authorization;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Infrastructure.ExecutionTargets;

namespace Lembos.Orchestrator.GraphQL.Delivery.Environments;

[ObjectType<EnvironmentVersionDto>]
public static partial class EnvironmentVersionNode
{
    /// <summary>
    /// The status of each section of a draft, and so whether it can be published. Publishing refuses on the same
    /// reading (ADR017). Null for a version that is not a draft.
    /// </summary>
    /// <remarks>
    /// Per version rather than batched: a page reads it only for the draft it shows.
    /// </remarks>
    [Operation<GetEnvironmentVersionReadinessQuery>]
    public static async Task<IReadOnlyList<ReadinessSectionDto>?> GetReadinessAsync(
        [Parent] EnvironmentVersionDto version,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        version.Status != VersionStatus.Draft
            ? null
            : await mediator.SendAsync<GetEnvironmentVersionReadinessQuery, IReadOnlyList<ReadinessSectionDto>?>(
                new GetEnvironmentVersionReadinessQuery(version.EnvironmentId, version.Id), cancellationToken);

    /// <summary>
    /// Where this version is built now: whether its foundation is, and in how many slots. A level counts when its
    /// current deployment was made from this version.
    /// </summary>
    [FieldPermission(PermissionNames.DeliveryEnvironmentInstancesRead)]
    public static async Task<EnvironmentVersionUseDto> GetBuiltInAsync(
        [Parent] EnvironmentVersionDto version,
        ILevelsBuiltFromEnvironmentVersionDataLoader levelsBuilt,
        CancellationToken cancellationToken) =>
        await levelsBuilt.LoadAsync(version.Id, cancellationToken) ?? new EnvironmentVersionUseDto(false, 0);
}

/// <summary>Resolves the target that an environment names, not only its id.</summary>
/// <remarks>
/// The environment's own list of targets is the version in force's. A draft that names another target, as every
/// first draft does, reads the target's name here.
/// </remarks>
[ObjectType<EnvironmentTargetModel>]
public static partial class EnvironmentTargetNode
{
    [FieldPermission(PermissionNames.InfrastructureExecutionTargetsRead)]
    public static async Task<ExecutionTargetModel?> GetTargetAsync(
        [Parent] EnvironmentTargetModel entry,
        IExecutionTargetByIdDataLoader executionTargetById,
        CancellationToken cancellationToken) =>
        await executionTargetById.LoadAsync(entry.TargetId, cancellationToken);
}

/// <summary>Resolves the target that a slot names in place of its version's target, not only its id.</summary>
[ObjectType<TargetEntryDto>]
public static partial class TargetEntryNode
{
    [FieldPermission(PermissionNames.InfrastructureExecutionTargetsRead)]
    public static async Task<ExecutionTargetModel?> GetTargetAsync(
        [Parent] TargetEntryDto entry,
        IExecutionTargetByIdDataLoader executionTargetById,
        CancellationToken cancellationToken) =>
        await executionTargetById.LoadAsync(entry.TargetId, cancellationToken);
}
