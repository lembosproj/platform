using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Delivery.Environments;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

[ObjectType<SlotInstanceModel>]
public static partial class SlotInstanceNode
{
    /// <inheritdoc cref="InstanceNode.GetEnvironmentAsync"/>
    [FieldPermission(PermissionNames.DeliveryEnvironmentsRead)]
    public static Task<EnvironmentModel?> GetEnvironmentAsync(
        [Parent] SlotInstanceModel instance,
        IEnvironmentByIdDataLoader environmentById,
        CancellationToken cancellationToken) =>
        InstanceFields.EnvironmentAsync(instance, environmentById, cancellationToken);

    /// <inheritdoc cref="InstanceNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] SlotInstanceModel instance,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        InstanceFields.OwnerAsync(instance, groupById, cancellationToken);

    /// <summary>
    /// The newest work at this slot, whatever its outcome: a build of the slot, its drain or its teardown. Null when
    /// there is none.
    /// </summary>
    [Operation<ListLatestGroupExecutionsAtQuery>]
    public static Task<GroupExecutionSummaryDto?> GetLatestGroupExecutionAsync(
        [Parent] SlotInstanceModel instance,
        ILatestGroupExecutionByInstanceIdDataLoader latestGroupExecutionByInstanceId,
        CancellationToken cancellationToken) =>
        InstanceFields.LatestGroupExecutionAsync(instance, latestGroupExecutionByInstanceId, cancellationToken);
}

[ObjectType<FoundationInstanceModel>]
public static partial class FoundationInstanceNode
{
    /// <inheritdoc cref="InstanceNode.GetEnvironmentAsync"/>
    [FieldPermission(PermissionNames.DeliveryEnvironmentsRead)]
    public static Task<EnvironmentModel?> GetEnvironmentAsync(
        [Parent] FoundationInstanceModel instance,
        IEnvironmentByIdDataLoader environmentById,
        CancellationToken cancellationToken) =>
        InstanceFields.EnvironmentAsync(instance, environmentById, cancellationToken);

    /// <inheritdoc cref="InstanceNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] FoundationInstanceModel instance,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        InstanceFields.OwnerAsync(instance, groupById, cancellationToken);

    /// <summary>
    /// The newest work at this foundation, whatever its outcome: a build of the foundation or its teardown. Null when
    /// there is none.
    /// </summary>
    [Operation<ListLatestGroupExecutionsAtQuery>]
    public static Task<GroupExecutionSummaryDto?> GetLatestGroupExecutionAsync(
        [Parent] FoundationInstanceModel instance,
        ILatestGroupExecutionByInstanceIdDataLoader latestGroupExecutionByInstanceId,
        CancellationToken cancellationToken) =>
        InstanceFields.LatestGroupExecutionAsync(instance, latestGroupExecutionByInstanceId, cancellationToken);
}
