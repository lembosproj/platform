using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <summary>
/// Abandons a draft version, removing it and freeing its tag.
/// </summary>
/// <remarks>
/// It removes the draft and does not withdraw it, and that difference matters. A version tag is unique within its
/// environment whatever the status of the existing version, so withdrawing an abandoned draft would reserve its tag
/// permanently. Nothing can have pinned a draft, so removing one breaks nothing.
/// <para>
/// It needs the archive permission, not the write permission. Removing something is a different authority from
/// creating it, and every other command here that retires something says the same.
/// </para>
/// </remarks>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsArchive)]
public sealed record DiscardEnvironmentDraftCommand(Guid Id, Guid VersionId)
    : ICommand<DiscardEnvironmentDraftCommand>;

internal sealed class DiscardEnvironmentDraftCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DiscardEnvironmentDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        DiscardEnvironmentDraftCommand request,
        CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        if (environment.FindVersion(request.VersionId) is not { } draft)
            throw new NotFoundException("Environment Version", request.VersionId);

        await DraftPreviewCheck.EnsureNotPlanningAsync(workflows, environment, draft, "discarding it", cancellationToken);

        // The aggregate refuses anything but a draft, and says why.
        environment.DiscardDraftVersion(request.VersionId, principal.PrincipalId);

        repository.Update(environment);
        return request.VersionId;
    }
}

/// <summary>
/// Adds a version and publishes it in one step. New instances then resolve from it.
/// </summary>
/// <remarks>
/// <para>Returns the new version's id, because the caller cannot work it out.</para>
/// Publishing is what changes the environment. Every realisation of this environment is then behind its desired state.
/// The slots that this version declares decide which realisations should exist at all. A declared slot with no
/// instance is realised here, and the publish queues a rollout of all of them. A slot may stop being declared only
/// after its instance drains and no occupant is left in it.
/// </remarks>
/// <param name="Targets">The execution targets it names, each under its key (ADR011).</param>
/// <param name="BlueprintVersionId">The environment blueprint version it is built from.</param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record PublishEnvironmentVersionCommand(
    Guid Id,
    string VersionTag,
    IReadOnlyList<TargetEntryDto> Targets,
    Guid BlueprintVersionId,
    IReadOnlyList<string>? RequiredCapabilities = null,
    bool AllowsCrossTargetSlots = false,
    IReadOnlyList<SlotDefinitionInput>? Slots = null,
    IReadOnlyList<EnvironmentOutputDto>? DeclaredOutputs = null,
    IReadOnlyList<InputValueInput>? InputValues = null,
    string? Description = null) : ICommand<PublishEnvironmentVersionCommand>;

internal sealed class PublishEnvironmentVersionCommandHandler(
    IEnvironmentRepository repository,
    IWorkloadInstanceRepository workloadInstances,
    IEnvironmentInstanceRepository environmentInstances,
    IBlueprintRepository blueprints,
    IExecutionTargetReader targets,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<PublishEnvironmentVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        PublishEnvironmentVersionCommand request,
        CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        await EnvironmentHandlers.EnsureDroppedSlotsDrainedAsync(
            environment,
            [.. (request.Slots ?? []).Select(slot => slot.Name)],
            environmentInstances,
            workloadInstances,
            cancellationToken);

        var version = environment.PublishNewVersion(
            request.VersionTag,
            EnvironmentHandlers.ToBlueprintVersionRef(request.BlueprintVersionId),
            await EnvironmentTargetEntries.ToEntriesAsync(request.Targets, targets, cancellationToken),
            request.RequiredCapabilities,
            request.AllowsCrossTargetSlots,
            await EnvironmentTargetEntries.ToSlotsAsync(request.Slots, targets, cancellationToken),
            EnvironmentHandlers.ToOutputs(request.DeclaredOutputs),
            SpecVersionInputMapping.ToInputValues(request.InputValues),
            request.Description,
            principal.PrincipalId);

        (await EnvironmentReadinessCheck.AssessAsync(environment, version, blueprints, targets, environmentInstances, workloadInstances, resolution: null, cancellationToken))
            .EnsurePublishable(environment.Describe(version));

        repository.Update(environment);

        await EnvironmentHandlers.RealiseDeclaredSlotsAsync(
            environment, environmentInstances, principal.RequirePrincipalId(), cancellationToken);

        return version.Id;
    }
}

/// <summary>Publishes a draft version of an environment. The version in force then builds what it changes.</summary>
/// <remarks>
/// <para>Returns the version's id.</para>
/// <para>
/// Over a torn-down environment, publishing alone builds nothing: a slot somebody destroyed is not built again by a
/// publish (ADR012). With <paramref name="Rebuild"/>, the publish also asks for every torn-down slot the version declares
/// to be built again, so the version's own provision builds the foundation and those slots. It is refused where the
/// environment is not torn down, or cannot be rebuilt.
/// </para>
/// </remarks>
/// <param name="Rebuild">Whether to build a torn-down environment again with the version: Publish and rebuild.</param>
[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record PublishEnvironmentDraftCommand(Guid Id, Guid VersionId, bool Rebuild = false)
    : ICommand<PublishEnvironmentDraftCommand>;

internal sealed class PublishEnvironmentDraftCommandHandler(
    IEnvironmentRepository repository,
    IWorkflowReader workflows,
    IWorkloadInstanceRepository workloadInstances,
    IEnvironmentInstanceRepository environmentInstances,
    IBlueprintRepository blueprints,
    IExecutionTargetReader targets,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership)
    : IRequestHandler<PublishEnvironmentDraftCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        PublishEnvironmentDraftCommand request,
        CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        // The whole reading, the other aggregates' part with it; the aggregate asks its own part again as it publishes.
        if (environment.FindVersion(request.VersionId) is { Status: VersionStatus.Draft } draft)
        {
            await DraftPreviewCheck.EnsureNotPlanningAsync(workflows, environment, draft, "publishing it", cancellationToken);

            (await EnvironmentReadinessCheck.AssessAsync(environment, draft, blueprints, targets, environmentInstances, workloadInstances, resolution: null, cancellationToken))
                .EnsurePublishable(environment.Describe(draft));
        }

        environment.PublishVersion(request.VersionId, principal.PrincipalId);

        repository.Update(environment);

        await EnvironmentHandlers.RealiseDeclaredSlotsAsync(
            environment, environmentInstances, principal.RequirePrincipalId(), cancellationToken);

        // Reinstated in the same save as the publish, so the version's provision, made once it is saved, lays them out
        // with the foundation: one build, rather than a second one racing it for the same levels.
        if (request.Rebuild)
        {
            await EnvironmentLevelBuild.ReinstateTornDownAsync(
                environment, environmentInstances, principal.RequirePrincipalId(), cancellationToken);
        }

        return request.VersionId;
    }
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsWrite)]
public sealed record DeprecateEnvironmentVersionCommand(Guid Id, Guid VersionId, string Reason)
    : ICommand<DeprecateEnvironmentVersionCommand>;

internal sealed class DeprecateEnvironmentVersionCommandHandler(
    IEnvironmentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<DeprecateEnvironmentVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        DeprecateEnvironmentVersionCommand request,
        CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        environment.DeprecateVersion(request.VersionId, request.Reason, principal.PrincipalId);

        repository.Update(environment);
        return request.VersionId;
    }
}

[RequiresPermission(PermissionNames.DeliveryEnvironmentsArchive)]
public sealed record WithdrawEnvironmentVersionCommand(Guid Id, Guid VersionId, string Reason)
    : ICommand<WithdrawEnvironmentVersionCommand>;

internal sealed class WithdrawEnvironmentVersionCommandHandler(
    IEnvironmentRepository repository,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<WithdrawEnvironmentVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(
        WithdrawEnvironmentVersionCommand request,
        CancellationToken cancellationToken)
    {
        var environment = await EnvironmentHandlers.LoadAsync(
            repository, ownership, request.Id, cancellationToken);

        environment.WithdrawVersion(request.VersionId, request.Reason, principal.PrincipalId);

        repository.Update(environment);
        return request.VersionId;
    }
}
