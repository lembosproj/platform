using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.States;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Automation.Workflows;
using Lembos.Orchestrator.GraphQL.Delivery.Environments;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Delivery.Instances;

/// <summary>
/// What every instance resolves beyond its own row. Each type resolves these fields under its own permission, because
/// a field inherited from an interface carries none.
/// </summary>
[InterfaceType<InstanceModel>]
public static partial class InstanceNode
{
    /// <summary>The group that owns this instance.</summary>
    public static Task<GroupModel?> GetOwnerAsync([Parent] InstanceModel instance) =>
        throw InstanceFields.Undeclared(instance, "owner");

    /// <summary>The environment this instance is in.</summary>
    public static Task<EnvironmentModel?> GetEnvironmentAsync([Parent] InstanceModel instance) =>
        throw InstanceFields.Undeclared(instance, "environment");

    /// <summary>The newest work at this instance, whatever its outcome. Null when there is none.</summary>
    public static Task<GroupExecutionSummaryDto?> GetLatestGroupExecutionAsync([Parent] InstanceModel instance) =>
        throw InstanceFields.Undeclared(instance, "latestGroupExecution");
}

/// <summary>A workload placed in one slot of one environment: a component's or a resource's.</summary>
[InterfaceType<WorkloadInstanceModel>]
public static partial class WorkloadInstanceNode
{
    /// <summary>
    /// The Terraform state Lembos keeps for it: its versions and the work that holds it. Null when none is kept. A
    /// chart keeps none, and neither does a level that keeps its state in its target.
    /// </summary>
    public static Task<StateFileModel?> GetKeptStateAsync([Parent] WorkloadInstanceModel instance) =>
        throw InstanceFields.Undeclared(instance, "keptState");

    /// <summary>
    /// How it has drifted, worked out now: its versions, and its inputs compared with the values its current deployment
    /// was applied with. Read it one instance at a time. A list compares only the versions (<c>hasDrifted</c>).
    /// </summary>
    public static Task<InstanceDriftDto?> GetDriftAsync([Parent] WorkloadInstanceModel instance) =>
        throw InstanceFields.Undeclared(instance, "drift");

    /// <summary>
    /// Why it may not be torn down now, written for the person reading. These are the reasons a teardown asked for now
    /// would be refused with: already going, protected by its retention, read by a component still deployed beside it,
    /// or held by other work. Null when it may be torn down. Decommission policy is judged only once the teardown is
    /// asked for.
    /// </summary>
    public static Task<string?> GetCannotBeTornDownBecauseAsync([Parent] WorkloadInstanceModel instance) =>
        throw InstanceFields.Undeclared(instance, "cannotBeTornDownBecause");

    /// <summary>
    /// What stands there, or what is being done to it, worked out by the server so that every page says it alike: being
    /// created, updated, torn down or checked, with the work that holds it; torn down; not built yet; partly built, with
    /// the build that stopped partway; or drifted, out of date, unobserved or current.
    /// </summary>
    public static Task<InstanceStandingDto> GetStandingAsync([Parent] WorkloadInstanceModel instance) =>
        throw InstanceFields.Undeclared(instance, "standing");

    /// <summary>
    /// The one next step here: what it is, what it does, why, and whether people must approve it (ADR012). Null when there
    /// is nothing to do: work is open here, or what is deployed is as Lembos left it.
    /// </summary>
    public static Task<NextStepAdviceDto?> GetNextStepAsync([Parent] WorkloadInstanceModel instance) =>
        throw InstanceFields.Undeclared(instance, "nextStep");

    /// <summary>
    /// What to do about the resources the latest work here found standing outside its tool's state: that work, to retry,
    /// and the same next step for each resource its run's page shows (ADR012). Null when there is nothing to do.
    /// </summary>
    [GraphQLDeprecated("Read nextStep, whose resources list the same.")]
    public static Task<InstanceNextStepsDto?> GetNextStepsAsync([Parent] WorkloadInstanceModel instance) =>
        throw InstanceFields.Undeclared(instance, "nextSteps");
}

/// <summary>A built level of an environment's blueprint.</summary>
[InterfaceType<EnvironmentInstanceModel>]
public static partial class EnvironmentInstanceNode;

/// <summary>The bodies each instance type resolves its shared fields with.</summary>
internal static class InstanceFields
{
    public static async Task<GroupModel?> OwnerAsync(
        InstanceModel instance, IGroupByIdDataLoader groupById, CancellationToken cancellationToken) =>
        await groupById.LoadAsync(instance.OwnerId, cancellationToken);

    public static async Task<EnvironmentModel?> EnvironmentAsync(
        InstanceModel instance, IEnvironmentByIdDataLoader environmentById, CancellationToken cancellationToken) =>
        await environmentById.LoadAsync(instance.EnvironmentId, cancellationToken);

    public static async Task<InstanceStandingDto> StandingAsync(
        WorkloadInstanceModel instance,
        ILatestGroupExecutionByInstanceIdDataLoader latestGroupExecutionByInstanceId,
        CancellationToken cancellationToken) =>
        InstanceStandings.Of(instance, await latestGroupExecutionByInstanceId.LoadAsync(instance.Id, cancellationToken));

    public static async Task<InstanceStandingDto> StandingAsync(
        EnvironmentInstanceModel level,
        ILatestGroupExecutionByInstanceIdDataLoader latestGroupExecutionByInstanceId,
        CancellationToken cancellationToken) =>
        InstanceStandings.Of(level, await latestGroupExecutionByInstanceId.LoadAsync(level.Id, cancellationToken));

    public static async Task<GroupExecutionSummaryDto?> LatestGroupExecutionAsync(
        InstanceModel instance,
        ILatestGroupExecutionByInstanceIdDataLoader latestGroupExecutionByInstanceId,
        CancellationToken cancellationToken) =>
        await latestGroupExecutionByInstanceId.LoadAsync(instance.Id, cancellationToken);

    public static async Task<StateFileModel?> KeptStateAsync(
        WorkloadInstanceModel instance, IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWorkloadStateFileQuery, StateFileModel?>(
            new GetWorkloadStateFileQuery(instance.EnvironmentId, instance.SlotName, instance.SubjectId), cancellationToken);

    public static async Task<InstanceDriftDto?> DriftAsync(
        WorkloadInstanceModel instance, IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWorkloadInstanceDriftQuery, InstanceDriftDto?>(
            new GetWorkloadInstanceDriftQuery(instance.Id), cancellationToken);

    public static async Task<string?> TeardownRefusalAsync(
        WorkloadInstanceModel instance, IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetWorkloadInstanceTeardownRefusalQuery, string?>(
            new GetWorkloadInstanceTeardownRefusalQuery(instance.Id), cancellationToken);

    public static async Task<NextStepAdviceDto?> NextStepAsync(
        WorkloadInstanceModel instance, IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetInstanceNextStepQuery, NextStepAdviceDto?>(
            new GetInstanceNextStepQuery(instance.Id), cancellationToken);

    public static async Task<InstanceNextStepsDto?> NextStepsAsync(
        WorkloadInstanceModel instance, IMediator mediator, CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetInstanceNextStepsQuery, InstanceNextStepsDto?>(
            new GetInstanceNextStepsQuery(instance.Id), cancellationToken);

    public static InvalidOperationException Undeclared(InstanceModel instance, string field) =>
        new($"{instance.GetType().Name} declares no '{field}' of its own; an inherited field carries no permission.");
}
