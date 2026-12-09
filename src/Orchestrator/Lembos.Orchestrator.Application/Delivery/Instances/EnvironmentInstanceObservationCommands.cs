using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

[RequiresPermission(InternalPermissionNames.Reconciliation.Observe)]
public sealed record RecordEnvironmentInstanceObservedStateCommand(
    Guid Id,
    DateTimeOffset ObservedAt,
    Guid? EnvironmentVersionId = null,
    Guid? BlueprintVersionId = null,
    string? InputsJson = null,
    [property: AcceptedValues(typeof(HealthStatus))] string Health = "Unknown",
    string? ReportedBy = null) : ICommand<RecordEnvironmentInstanceObservedStateCommand>;

internal sealed class RecordEnvironmentInstanceObservedStateCommandHandler(
    IEnvironmentInstanceRepository repository,
    IEnvironmentRepository environments,
    ICurrentPrincipal principal)
    : IRequestHandler<RecordEnvironmentInstanceObservedStateCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        RecordEnvironmentInstanceObservedStateCommand request,
        CancellationToken cancellationToken)
    {
        var instance = await EnvironmentInstanceHandlers.LoadForObservationAsync(
            repository, request.Id, cancellationToken);

        // An observer reports the version it found, and the signature is what that version builds the slot from —
        // derived here rather than accepted, so a report cannot claim a build nothing describes.
        var reportedVersion = request.EnvironmentVersionId is { } reportedId
            ? (await environments.GetAsync(instance.EnvironmentRef.Id, cancellationToken))?.FindVersion(reportedId)
            : null;

        var observed = new EnvironmentObservedState(
            request.EnvironmentVersionId is { } versionId
                ? EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, versionId)
                : null,
            reportedVersion?.FindSlot(instance.SlotName) is { } reportedSlot ? reportedVersion.SlotBuildSignature(reportedSlot) : null,
            request.BlueprintVersionId is { } blueprintVersionId
                ? EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersionId)
                : null,
            request.InputsJson,
            RequestMapping.ToEnum<HealthStatus>(request.Health, "health status"),
            request.ReportedBy);

        instance.RecordObservedState(observed, request.ObservedAt, principal.PrincipalId);

        repository.Update(instance);
        return instance.Id;
    }
}

[RequiresPermission(InternalPermissionNames.Reconciliation.Observe)]
public sealed record RecordEnvironmentInstanceHealthCommand(
    Guid Id,
    [property: AcceptedValues(typeof(HealthStatus))] string Health,
    DateTimeOffset CheckedAt,
    string? ReportedBy = null) : ICommand<RecordEnvironmentInstanceHealthCommand>;

internal sealed class RecordEnvironmentInstanceHealthCommandHandler(
    IEnvironmentInstanceRepository repository,
    ICurrentPrincipal principal)
    : IRequestHandler<RecordEnvironmentInstanceHealthCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        RecordEnvironmentInstanceHealthCommand request,
        CancellationToken cancellationToken)
    {
        var instance = await EnvironmentInstanceHandlers.LoadForObservationAsync(
            repository, request.Id, cancellationToken);

        instance.RecordHealthCheck(
            RequestMapping.ToEnum<HealthStatus>(request.Health, "health status"),
            request.ReportedBy,
            request.CheckedAt,
            principal.PrincipalId);

        repository.Update(instance);
        return instance.Id;
    }
}
