using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <summary>
/// The execution targets that an environment uses. These are the registered targets that its version in force names,
/// for the version and for each slot, and every target that its blueprint, or anything realised in it, generated
/// (ADR011).
/// </summary>
/// <remarks>
/// Both halves are listed, because they answer one question from two sides. A registered account is where the
/// environment's levels are provisioned. What the levels generated, such as a cluster or a namespace on it, is where
/// work in a slot is deployed. With only the first half, "which cluster does eu-west deploy to" has no answer except by
/// reading a slot's outputs.
/// </remarks>
[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsRead)]
public sealed record ListEnvironmentExecutionTargetsQuery(Guid EnvironmentId)
    : IQuery<ListEnvironmentExecutionTargetsQuery, IReadOnlyList<ExecutionTargetModel>>;

internal sealed class ListEnvironmentExecutionTargetsQueryHandler(
    IEnvironmentReader environments,
    IExecutionTargetReadStore targets)
    : IRequestHandler<ListEnvironmentExecutionTargetsQuery, ValueTask<IReadOnlyList<ExecutionTargetModel>>>
{
    public async ValueTask<IReadOnlyList<ExecutionTargetModel>> Handle(
        ListEnvironmentExecutionTargetsQuery request,
        CancellationToken cancellationToken)
    {
        var environment = await environments.GetAsync(request.EnvironmentId, cancellationToken)
            ?? throw new NotFoundException(EnvironmentHandlers.EntityType, request.EnvironmentId);

        var registeredIds = environment.EffectiveVersion is { } version
            ? version.Targets
                .Concat(version.Slots.SelectMany(version.EffectiveTargetsFor))
                .Select(target => target.TargetRef.Id)
                .Distinct().ToList()
            : [];

        var registered = await targets.GetByIdsAsync(registeredIds, cancellationToken);
        var generated = await targets.ListGeneratedForEnvironmentAsync(environment.Id, cancellationToken);

        return
        [
            .. registeredIds.Where(registered.ContainsKey).Select(id => registered[id]),
            .. generated
        ];
    }
}

/// <summary>
/// The status of each target that the environment's blueprint declares: per slot for a slot-level target, and once for
/// a foundation target. When a target was not made, it also lists the fields that no level produced (ADR011).
/// </summary>
/// <remarks>
/// It answers "why is there no cluster for eu-west". The reason is a level that has not been built, or a level that
/// was built and did not publish what the mapping reads. Without this query the target is just absent, and the reason
/// is worked out during a build and then lost.
/// </remarks>
[RequiresPermission(PermissionNames.InfrastructureExecutionTargetsRead)]
public sealed record ListEnvironmentTargetGenerationsQuery(Guid EnvironmentId)
    : IQuery<ListEnvironmentTargetGenerationsQuery, IReadOnlyList<TargetGenerationReportModel>>;

/// <param name="SlotName">Null for a foundation target, which every slot shares.</param>
/// <param name="TargetId">The target made for it, if one exists — in service or not.</param>
/// <param name="Unresolved">Each field no level produced, as <c>field ← reference</c>.</param>
public sealed record TargetGenerationReportModel(
    string? SlotName,
    EnvironmentLevel Level,
    ExecutionTargetType Type,
    CredentialMethod Method,
    Instances.TargetGenerationStatus Status,
    Guid? TargetId,
    IReadOnlyList<string> Unresolved);

internal sealed class ListEnvironmentTargetGenerationsQueryHandler(
    IEnvironmentReader environments,
    Domain.Aggregates.Delivery.Instances.IEnvironmentInstanceReader instances,
    Domain.Aggregates.Infrastructure.Blueprints.IBlueprintReader blueprints,
    Domain.Aggregates.Infrastructure.ExecutionTargets.IExecutionTargetReader targets)
    : IRequestHandler<ListEnvironmentTargetGenerationsQuery, ValueTask<IReadOnlyList<TargetGenerationReportModel>>>
{
    public async ValueTask<IReadOnlyList<TargetGenerationReportModel>> Handle(
        ListEnvironmentTargetGenerationsQuery request,
        CancellationToken cancellationToken)
    {
        var environment = await environments.GetAsync(request.EnvironmentId, cancellationToken)
            ?? throw new NotFoundException(EnvironmentHandlers.EntityType, request.EnvironmentId);

        var diagnoses = await Instances.GeneratedTargetResolver.DiagnoseAsync(
            environment,
            await instances.GetForEnvironmentAsync(environment.Id, cancellationToken),
            await instances.GetFoundationAsync(environment.Id, cancellationToken),
            blueprints, targets, cancellationToken);

        return
        [
            .. diagnoses.Select(diagnosis => new TargetGenerationReportModel(
                diagnosis.SlotName,
                diagnosis.Generation.Level,
                diagnosis.Generation.Type,
                diagnosis.Generation.Method,
                diagnosis.Status,
                diagnosis.Target?.Id,
                diagnosis.Unresolved))
        ];
    }
}
