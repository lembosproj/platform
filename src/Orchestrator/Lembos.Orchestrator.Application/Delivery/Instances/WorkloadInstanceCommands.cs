using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Resources;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

internal static class WorkloadInstanceHandlers
{
    internal const string EntityType = "WorkloadInstance";

    internal static ValueTask<WorkloadInstance> LoadAsync(
        IWorkloadInstanceReader repository,
        IOwnershipGuard ownership,
        Guid id,
        CancellationToken ct) =>
        OwnedEntities.LoadReachableAsync(
            repository.GetAsync, ownership, id, EntityType,
            instance => instance.SubjectRef, instance => name => $"{name} in {instance.SlotName}", ct);

    /// <summary>
    /// The subject ref must match the instance type, and the aggregate enforces this. Building the ref here means the
    /// caller sends an id and a type, rather than a ref that could disagree with the type.
    /// </summary>
    internal static EntityRef ToSubjectRef(InstanceType type, Guid subjectId) => type switch
    {
        InstanceType.Component => EntityRef.To(CatalogEntityTypes.Component, subjectId),
        InstanceType.Resource => EntityRef.To(CatalogEntityTypes.Resource, subjectId),
        _ => throw new OrchestratorDomainException($"Unhandled instance type '{type}'.")
    };

    internal static DesiredState ToDesired(DesiredStateDto desired)
    {
        ArgumentNullException.ThrowIfNull(desired);

        return new DesiredState(
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, desired.BlueprintVersionId),
            desired.ArtifactId is { } artifactId ? EntityRef.To(InfrastructureEntityTypes.Artifact, artifactId) : null,
            desired.InstanceSpecVersionId is { } specVersionId
                ? EntityRef.To(InstanceSpecVersion.SpecVersionRefType, specVersionId)
                : null,
            desired.EnvironmentVersionId is { } environmentVersionId
                ? EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, environmentVersionId)
                : null,
            desired.InputsJson);
    }

    internal static ObservedState ToObserved(ObservedStateDto observed)
    {
        ArgumentNullException.ThrowIfNull(observed);

        return new ObservedState(
            observed.BlueprintVersionId is { } blueprintVersionId
                ? EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, blueprintVersionId)
                : null,
            observed.ArtifactId is { } artifactId ? EntityRef.To(InfrastructureEntityTypes.Artifact, artifactId) : null,
            observed.InputsJson,
            RequestMapping.ToEnum<HealthStatus>(observed.Health, "health status"),
            observed.ReportedBy);
    }
}

/// <param name="Health">
/// A <c>HealthStatus</c> value: <c>Unknown</c>, <c>Healthy</c>, <c>Degraded</c> or <c>Unhealthy</c>.
/// </param>
[RequiresPermission(InternalPermissionNames.Reconciliation.Observe)]
public sealed record RecordWorkloadInstanceHealthCommand(Guid Id, string Health, string? ReportedBy = null)
    : ICommand<RecordWorkloadInstanceHealthCommand>;

internal sealed class RecordWorkloadInstanceHealthCommandHandler(IWorkloadInstanceRepository repository)
    : IRequestHandler<RecordWorkloadInstanceHealthCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        RecordWorkloadInstanceHealthCommand request,
        CancellationToken cancellationToken)
    {
        var instance = await repository.GetAsync(request.Id, cancellationToken)
            ?? throw new NotFoundException(WorkloadInstanceHandlers.EntityType, request.Id);

        instance.RecordHealthCheck(
            RequestMapping.ToEnum<HealthStatus>(request.Health, "health status"),
            request.ReportedBy,
            DateTimeOffset.UtcNow);

        repository.Update(instance);
        return instance.Id;
    }
}

/// <summary>
/// Keeps a placement whose teardown ended without taking it away: a destroy that failed, was cancelled or was
/// refused. The placement then reads as it did before the teardown, not as being taken away for ever.
/// </summary>
/// <remarks>
/// The command is refused while a teardown still holds the placement. That workflow is still taking it away, and
/// cancelling the workflow is the way to keep the placement. Asking for the teardown again is the other way out of the
/// same state.
/// </remarks>
/// <param name="SubjectType"><c>Component</c> or <c>Resource</c>.</param>
[RequiresPermission(PermissionNames.AutomationWorkflowsWrite)]
public sealed record KeepPlacementCommand(string SubjectType, Guid SubjectId, Guid EnvironmentId, string SlotName)
    : ICommand<KeepPlacementCommand>;

internal sealed class KeepPlacementCommandHandler(
    IGroupExecutionRepository executions,
    IComponentRepository components,
    IResourceRepository resources,
    IWorkloadInstanceRepository workloadInstances,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<KeepPlacementCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(KeepPlacementCommand request, CancellationToken cancellationToken)
    {
        var isResource = string.Equals(
            request.SubjectType, nameof(InstanceType.Resource), StringComparison.OrdinalIgnoreCase);

        var subjectRef = isResource
            ? EntityRef.To(CatalogEntityTypes.Resource, request.SubjectId)
            : EntityRef.To(CatalogEntityTypes.Component, request.SubjectId);

        if (isResource)
            await SubjectReachCheck.EnsureReachesResourceAsync(resources, ownership, request.SubjectId, cancellationToken);
        else
            await SubjectReachCheck.EnsureReachesComponentAsync(components, ownership, request.SubjectId, cancellationToken);

        var slotName = request.SlotName.Trim().ToLowerInvariant();

        var instance = await workloadInstances.GetByKeyAsync(subjectRef, request.EnvironmentId, slotName, cancellationToken)
            ?? throw new NotFoundException("WorkloadInstance", $"{request.SubjectId}/{slotName}");

        if (await executions.FindHolderAsync(instance.Id, cancellationToken) is not null)
            throw new OrchestratorDomainException("Its teardown is still running. Cancel that workflow to keep it.");

        instance.Keep(principal.RequirePrincipalId());
        workloadInstances.Update(instance);

        return instance.Id;
    }
}
