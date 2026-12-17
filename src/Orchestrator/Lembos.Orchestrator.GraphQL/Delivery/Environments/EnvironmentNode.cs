using DispatchR;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Application.Organization.Groups;
using Lembos.Orchestrator.GraphQL.Delivery.Instances;
using Lembos.Orchestrator.GraphQL.Execution;
using Lembos.Orchestrator.GraphQL.Organization.Groups;

namespace Lembos.Orchestrator.GraphQL.Delivery.Environments;

[ObjectType<EnvironmentModel>]
public static partial class EnvironmentNode
{
    [FieldPermission(PermissionNames.OrganizationGroupsRead)]
    public static async Task<GroupModel?> GetOwnerAsync(
        [Parent] EnvironmentModel subject,
        IGroupByIdDataLoader groupById,
        CancellationToken cancellationToken) =>
        await groupById.LoadAsync(subject.OwnerId, cancellationToken);

    /// <summary>Every published and draft version of this environment, newest first.</summary>
    [FieldPermission(PermissionNames.DeliveryEnvironmentsRead)]
    public static async Task<IReadOnlyList<EnvironmentVersionDto>> GetVersionsAsync(
        [Parent] EnvironmentModel subject,
        IVersionsByEnvironmentIdDataLoader versionsByEnvironmentId,
        CancellationToken cancellationToken) =>
        await versionsByEnvironmentId.LoadAsync(subject.Id, cancellationToken) ?? [];

    /// <summary>The version new instances resolve from, or null while nothing has been published.</summary>
    /// <remarks>
    /// Picked by the flag the read store sets from the aggregate, not recomputed here (see ADR009).
    /// </remarks>
    [FieldPermission(PermissionNames.DeliveryEnvironmentsRead)]
    public static async Task<EnvironmentVersionDto?> GetEffectiveVersionAsync(
        [Parent] EnvironmentModel subject,
        IVersionsByEnvironmentIdDataLoader versionsByEnvironmentId,
        CancellationToken cancellationToken)
    {
        var versions = await versionsByEnvironmentId.LoadAsync(subject.Id, cancellationToken);
        return versions?.FirstOrDefault(version => version.IsEffective);
    }

    /// <summary>
    /// The execution targets this environment uses: first the registered ones its version in force names, then every
    /// one that its blueprint, or anything realised in it, generated.
    /// </summary>
    /// <remarks>
    /// Per environment rather than batched: only one environment's page reads it, and it needs the version in force.
    /// </remarks>
    [Operation<ListEnvironmentExecutionTargetsQuery>]
    public static async Task<IReadOnlyList<ExecutionTargetModel>> GetExecutionTargetsAsync(
        [Parent] EnvironmentModel subject,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListEnvironmentExecutionTargetsQuery, IReadOnlyList<ExecutionTargetModel>>(
            new ListEnvironmentExecutionTargetsQuery(subject.Id), cancellationToken);

    /// <summary>
    /// The status of each target the environment's blueprint declares, per slot. For a target that was not made, it
    /// also lists the fields that no level produced.
    /// </summary>
    [Operation<ListEnvironmentTargetGenerationsQuery>]
    public static async Task<IReadOnlyList<TargetGenerationReportModel>> GetTargetGenerationsAsync(
        [Parent] EnvironmentModel subject,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ListEnvironmentTargetGenerationsQuery, IReadOnlyList<TargetGenerationReportModel>>(
            new ListEnvironmentTargetGenerationsQuery(subject.Id), cancellationToken);

    /// <summary>How this environment is realised, one entry per slot.</summary>
    /// <remarks>
    /// Whether the environment is usable is answered per slot here, not by one field on the environment. One slot can
    /// fail while the rest are fine.
    /// </remarks>
    [FieldPermission(PermissionNames.DeliveryEnvironmentInstancesRead)]
    public static async Task<IReadOnlyList<SlotInstanceModel>> GetInstancesAsync(
        [Parent] EnvironmentModel subject,
        IInstancesByEnvironmentIdDataLoader instancesByEnvironmentId,
        CancellationToken cancellationToken) =>
        await instancesByEnvironmentId.LoadAsync(subject.Id, cancellationToken) ?? [];

    /// <summary>
    /// The environment's foundation: the landing zone that every slot runs on. It drifts on its own, not in every slot
    /// at once. Null until the environment is first realised.
    /// </summary>
    [FieldPermission(PermissionNames.DeliveryEnvironmentInstancesRead)]
    public static async Task<FoundationInstanceModel?> GetFoundationAsync(
        [Parent] EnvironmentModel subject,
        IFoundationByEnvironmentIdDataLoader foundationByEnvironmentId,
        CancellationToken cancellationToken) =>
        await foundationByEnvironmentId.LoadAsync(subject.Id, cancellationToken);

    /// <summary>
    /// Where the environment is torn down, what Rebuild brings back and whether it can now; null while its foundation
    /// stands, or was never built. Publishing alone builds nothing over a torn-down environment.
    /// </summary>
    [FieldPermission(PermissionNames.DeliveryEnvironmentInstancesRead)]
    public static async Task<EnvironmentRebuildModel?> GetRebuildAsync(
        [Parent] EnvironmentModel subject,
        IInstancesByEnvironmentIdDataLoader instancesByEnvironmentId,
        IFoundationByEnvironmentIdDataLoader foundationByEnvironmentId,
        IVersionsByEnvironmentIdDataLoader versionsByEnvironmentId,
        CancellationToken cancellationToken)
    {
        var foundation = await foundationByEnvironmentId.LoadAsync(subject.Id, cancellationToken);

        if (!EnvironmentRebuild.IsTornDown(foundation?.Lifecycle))
            return null;

        var slots = await instancesByEnvironmentId.LoadAsync(subject.Id, cancellationToken) ?? [];
        var inForce = (await versionsByEnvironmentId.LoadAsync(subject.Id, cancellationToken))
            ?.FirstOrDefault(version => version.IsEffective);
        var names = EnvironmentRebuild.SlotsOf(
            slots.Select(slot => (slot.SlotName, slot.Lifecycle)), inForce?.Slots.Select(slot => slot.Name) ?? []);

        return new EnvironmentRebuildModel(
            names,
            foundation!.Deployments.LastOrDefault()?.EndedAt,
            EnvironmentRebuild.Refusal(
                subject.QualifiedName, subject.Status == EnvironmentStatus.Archived, inForce?.VersionTag, names));
    }

    /// <summary>
    /// Why the environment cannot be torn down now. Null while a slot or its foundation still exists. The teardown
    /// command refuses by the same rule, so a page offers no teardown that the server would refuse.
    /// </summary>
    [FieldPermission(PermissionNames.DeliveryEnvironmentInstancesRead)]
    public static async Task<string?> GetTeardownRefusalAsync(
        [Parent] EnvironmentModel subject,
        IInstancesByEnvironmentIdDataLoader instancesByEnvironmentId,
        IFoundationByEnvironmentIdDataLoader foundationByEnvironmentId,
        CancellationToken cancellationToken)
    {
        var slots = await instancesByEnvironmentId.LoadAsync(subject.Id, cancellationToken) ?? [];
        var foundation = await foundationByEnvironmentId.LoadAsync(subject.Id, cancellationToken);

        return EnvironmentTeardown.Refusal(
            subject.QualifiedName, slots.Select(slot => slot.Lifecycle), foundation?.Deployment is not null);
    }
}
