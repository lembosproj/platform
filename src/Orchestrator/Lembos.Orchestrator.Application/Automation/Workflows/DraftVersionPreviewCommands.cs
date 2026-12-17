using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Delivery.Environments;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// Previews what publishing a draft version would change in what is already built: a
/// <see cref="DraftVersionPreviewWorkflow"/> that plans each built level whose build the draft changes, and changes
/// nothing (ADR012).
/// </summary>
/// <remarks>
/// <b>A question, not a proposal.</b> The impact analysis answers from the declarations alone. That is instant and
/// free, but it cannot say whether changing a dimension relabels a cluster or replaces one. Only the module knows that,
/// and only against the live account. This command is how somebody asks the module, and the workflow it makes has no
/// apply step, so asking can never change anything. <see cref="PreviewLevelResolver"/> decides which levels it plans.
/// <para>
/// <b>Asked once per draft as it is.</b> Where a preview of the draft as it is now is planning or has planned, the
/// command returns that preview. The publish sheet asks each time it opens, and a second plan of the same draft would
/// only say the same thing again. A preview that failed, was cancelled or went stale is asked for again.
/// </para>
/// </remarks>
/// <returns>The preview's id.</returns>
[RequiresPermission(PermissionNames.AutomationWorkflowsWrite)]
public sealed record PreviewDraftVersionCommand(Guid EnvironmentId, Guid VersionId) : ICommand<PreviewDraftVersionCommand>;

internal sealed class PreviewDraftVersionCommandHandler(
    InstanceWorkflowStarter starter,
    IWorkflowReader workflows,
    IEnvironmentInstanceRepository instances,
    IEnvironmentRepository environments,
    IBlueprintRepository blueprints,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership)
    : IRequestHandler<PreviewDraftVersionCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(PreviewDraftVersionCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var environment = await EnvironmentHandlers.LoadAsync(
            environments, ownership, request.EnvironmentId, cancellationToken);

        var version = environment.Versions.FirstOrDefault(candidate => candidate.Id == request.VersionId)
            ?? throw new NotFoundException("Environment Version", request.VersionId);

        if (await DraftPreviewReader.ReusableAsync(workflows, instances, environment, version, cancellationToken) is { } current)
            return current.Id;

        var planned = await PreviewLevelResolver.ResolveAsync(environment, version, instances, blueprints, cancellationToken);

        if (planned is not { Refusal: null, BlueprintVersionRef: { } blueprintVersionRef })
            throw new OrchestratorDomainException(planned.Refusal!);

        var environmentRef = environment.ToRef();
        var versionRef = EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, version.Id);

        var preview = await starter.MakeQuestionAsync(
            DraftVersionPreviewWorkflow.For(
                environmentRef,
                [
                    .. planned.Levels.Select(level => new PreviewStepGroup(
                        level.Level, level.Instance, environmentRef, level.SlotName, level.Tool, blueprintVersionRef,
                        versionRef))
                ],
                version.ContentHash!,
                actorId),
            group => group.Level == InstanceType.Foundation
                ? $"the foundation of '{environment.Name}'"
                : $"'{environment.Name}/{group.SlotName}'",
            actorId,
            cancellationToken);

        return preview.Id;
    }
}

/// <summary>
/// Stops a draft's preview: every group of it that has not ended is cancelled, at once where nothing runs and otherwise
/// once its tool has stopped. The draft can then be changed, published or discarded again (ADR012).
/// </summary>
[RequiresPermission(PermissionNames.AutomationWorkflowsWrite)]
public sealed record CancelDraftVersionPreviewCommand(Guid Id) : ICommand<CancelDraftVersionPreviewCommand>;

internal sealed class CancelDraftVersionPreviewCommandHandler(
    IWorkflowRepository workflows,
    IGroupExecutionRepository executions,
    IEnvironmentRepository environments,
    ICurrentPrincipal principal,
    IOwnershipGuard ownership) : IRequestHandler<CancelDraftVersionPreviewCommand, ValueTask<Guid>>
{
    private const string Reason = "Cancelled from the publish sheet.";

    public async ValueTask<Guid> Handle(CancelDraftVersionPreviewCommand request, CancellationToken cancellationToken)
    {
        var actorId = principal.RequirePrincipalId();

        var preview = await workflows.GetAsync(request.Id, cancellationToken) as DraftVersionPreviewWorkflow
            ?? throw new NotFoundException("Draft Version Preview", request.Id);

        // Reach over the environment it previews, as asking for it took.
        await EnvironmentHandlers.LoadAsync(environments, ownership, preview.Subject.Id, cancellationToken);

        if (preview.LatestAttempt is not { IsRunning: true } latest)
            return preview.Id;

        foreach (var execution in await executions.ListForAttemptAsync(preview.Id, latest.Sequence, cancellationToken))
        {
            if (!execution.IsEnded)
                execution.RequestCancel(Reason, actorId);
        }

        return preview.Id;
    }
}
