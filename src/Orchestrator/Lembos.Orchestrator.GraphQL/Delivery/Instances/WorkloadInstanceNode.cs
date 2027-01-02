using DispatchR;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Catalog.Components;
using Lembos.Orchestrator.Application.Catalog.Resources;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Catalog.Components;
using Lembos.Orchestrator.GraphQL.Catalog.Resources;
using Lembos.Orchestrator.GraphQL.Delivery.Environments;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

[ObjectType<ComponentInstanceModel>]
public static partial class ComponentInstanceNode
{
    /// <inheritdoc cref="WorkloadInstanceNode.GetDriftAsync"/>
    [Operation<GetWorkloadInstanceDriftQuery>]
    public static Task<InstanceDriftDto?> GetDriftAsync(
        [Parent] ComponentInstanceModel instance,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        InstanceFields.DriftAsync(instance, mediator, cancellationToken);

    /// <inheritdoc cref="WorkloadInstanceNode.GetCannotBeTornDownBecauseAsync"/>
    [Operation<GetWorkloadInstanceTeardownRefusalQuery>]
    public static Task<string?> GetCannotBeTornDownBecauseAsync(
        [Parent] ComponentInstanceModel instance,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        InstanceFields.TeardownRefusalAsync(instance, mediator, cancellationToken);

    /// <inheritdoc cref="WorkloadInstanceNode.GetNextStepAsync"/>
    [Operation<GetInstanceNextStepQuery>]
    public static Task<NextStepAdviceDto?> GetNextStepAsync(
        [Parent] ComponentInstanceModel instance,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        InstanceFields.NextStepAsync(instance, mediator, cancellationToken);

    /// <inheritdoc cref="WorkloadInstanceNode.GetNextStepsAsync"/>
    [Operation<GetInstanceNextStepsQuery>]
    [GraphQLDeprecated("Read nextStep, whose resources list the same.")]
    public static Task<InstanceNextStepsDto?> GetNextStepsAsync(
        [Parent] ComponentInstanceModel instance,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        InstanceFields.NextStepsAsync(instance, mediator, cancellationToken);

    /// <inheritdoc cref="WorkloadInstanceNode.GetKeptStateAsync"/>
    [Operation<GetWorkloadStateFileQuery>]
    public static Task<StateFileModel?> GetKeptStateAsync(
        [Parent] ComponentInstanceModel instance,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        InstanceFields.KeptStateAsync(instance, mediator, cancellationToken);

    /// <inheritdoc cref="InstanceNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] ComponentInstanceModel instance,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        InstanceFields.OwnerAsync(instance, groupById, cancellationToken);

    /// <inheritdoc cref="InstanceNode.GetEnvironmentAsync"/>
    [FieldPermission(PermissionNames.DeliveryEnvironmentsRead)]
    public static Task<EnvironmentModel?> GetEnvironmentAsync(
        [Parent] ComponentInstanceModel instance,
        IEnvironmentByIdDataLoader environmentById,
        CancellationToken cancellationToken) =>
        InstanceFields.EnvironmentAsync(instance, environmentById, cancellationToken);

    /// <summary>
    /// The newest work at this placement, whatever its outcome: a deploy, a rollback or a teardown. Null when there is
    /// none.
    /// </summary>
    [Operation<ListLatestGroupExecutionsAtQuery>]
    public static async Task<GroupExecutionSummaryDto?> GetLatestGroupExecutionAsync(
        [Parent] ComponentInstanceModel instance,
        ILatestGroupExecutionByInstanceIdDataLoader latestGroupExecutionByInstanceId,
        CancellationToken cancellationToken) =>
        await latestGroupExecutionByInstanceId.LoadAsync(instance.Id, cancellationToken);

    /// <inheritdoc cref="WorkloadInstanceNode.GetStandingAsync"/>
    [FieldPermission(PermissionNames.AutomationWorkflowsRead)]
    public static Task<InstanceStandingDto> GetStandingAsync(
        [Parent] ComponentInstanceModel instance,
        ILatestGroupExecutionByInstanceIdDataLoader latestGroupExecutionByInstanceId,
        CancellationToken cancellationToken) =>
        InstanceFields.StandingAsync(instance, latestGroupExecutionByInstanceId, cancellationToken);

    [FieldPermission(PermissionNames.CatalogComponentsRead)]
    public static async Task<ComponentModel?> GetComponentAsync(
        [Parent] ComponentInstanceModel instance,
        IComponentByIdDataLoader componentById,
        CancellationToken cancellationToken) =>
        await componentById.LoadAsync(instance.SubjectId, cancellationToken);
}

[ObjectType<ResourceInstanceModel>]
public static partial class ResourceInstanceNode
{
    /// <inheritdoc cref="WorkloadInstanceNode.GetDriftAsync"/>
    [Operation<GetWorkloadInstanceDriftQuery>]
    public static Task<InstanceDriftDto?> GetDriftAsync(
        [Parent] ResourceInstanceModel instance,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        InstanceFields.DriftAsync(instance, mediator, cancellationToken);

    /// <inheritdoc cref="WorkloadInstanceNode.GetCannotBeTornDownBecauseAsync"/>
    [Operation<GetWorkloadInstanceTeardownRefusalQuery>]
    public static Task<string?> GetCannotBeTornDownBecauseAsync(
        [Parent] ResourceInstanceModel instance,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        InstanceFields.TeardownRefusalAsync(instance, mediator, cancellationToken);

    /// <inheritdoc cref="WorkloadInstanceNode.GetNextStepAsync"/>
    [Operation<GetInstanceNextStepQuery>]
    public static Task<NextStepAdviceDto?> GetNextStepAsync(
        [Parent] ResourceInstanceModel instance,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        InstanceFields.NextStepAsync(instance, mediator, cancellationToken);

    /// <inheritdoc cref="WorkloadInstanceNode.GetNextStepsAsync"/>
    [Operation<GetInstanceNextStepsQuery>]
    [GraphQLDeprecated("Read nextStep, whose resources list the same.")]
    public static Task<InstanceNextStepsDto?> GetNextStepsAsync(
        [Parent] ResourceInstanceModel instance,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        InstanceFields.NextStepsAsync(instance, mediator, cancellationToken);

    /// <inheritdoc cref="WorkloadInstanceNode.GetKeptStateAsync"/>
    [Operation<GetWorkloadStateFileQuery>]
    public static Task<StateFileModel?> GetKeptStateAsync(
        [Parent] ResourceInstanceModel instance,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        InstanceFields.KeptStateAsync(instance, mediator, cancellationToken);

    /// <inheritdoc cref="InstanceNode.GetOwnerAsync"/>
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static Task<GroupModel?> GetOwnerAsync(
        [Parent] ResourceInstanceModel instance,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        InstanceFields.OwnerAsync(instance, groupById, cancellationToken);

    /// <inheritdoc cref="InstanceNode.GetEnvironmentAsync"/>
    [FieldPermission(PermissionNames.DeliveryEnvironmentsRead)]
    public static Task<EnvironmentModel?> GetEnvironmentAsync(
        [Parent] ResourceInstanceModel instance,
        IEnvironmentByIdDataLoader environmentById,
        CancellationToken cancellationToken) =>
        InstanceFields.EnvironmentAsync(instance, environmentById, cancellationToken);

    /// <summary>
    /// The newest work at this placement, whatever its outcome: a deploy, a rollback or a teardown. Null when there is
    /// none.
    /// </summary>
    [Operation<ListLatestGroupExecutionsAtQuery>]
    public static async Task<GroupExecutionSummaryDto?> GetLatestGroupExecutionAsync(
        [Parent] ResourceInstanceModel instance,
        ILatestGroupExecutionByInstanceIdDataLoader latestGroupExecutionByInstanceId,
        CancellationToken cancellationToken) =>
        await latestGroupExecutionByInstanceId.LoadAsync(instance.Id, cancellationToken);

    /// <inheritdoc cref="WorkloadInstanceNode.GetStandingAsync"/>
    [FieldPermission(PermissionNames.AutomationWorkflowsRead)]
    public static Task<InstanceStandingDto> GetStandingAsync(
        [Parent] ResourceInstanceModel instance,
        ILatestGroupExecutionByInstanceIdDataLoader latestGroupExecutionByInstanceId,
        CancellationToken cancellationToken) =>
        InstanceFields.StandingAsync(instance, latestGroupExecutionByInstanceId, cancellationToken);

    [FieldPermission(PermissionNames.CatalogResourcesRead)]
    public static async Task<ResourceModel?> GetResourceAsync(
        [Parent] ResourceInstanceModel instance,
        IResourceByIdDataLoader resourceById,
        CancellationToken cancellationToken) =>
        await resourceById.LoadAsync(instance.SubjectId, cancellationToken);
}
