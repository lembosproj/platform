using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>One step of one group execution, as a worker was handed it.</summary>
public sealed record WorkflowStepRef(Guid GroupExecutionId, string StepKey);

/// <summary>
/// What a handler works from to record a step report: the group execution the report is for, and its workflow. Loading
/// it holds the report to its attempt (ADR012).
/// </summary>
internal sealed record WorkflowStepContext(GroupExecution Execution, Workflow Workflow)
{
    /// <summary>
    /// The execution holding <paramref name="step"/>, with its workflow. Refused once the attempt has ended, unless the
    /// step had already ended too. Then the report is a redelivery and changes nothing (ADR007).
    /// </summary>
    public static async ValueTask<WorkflowStepContext> LoadAsync(
        WorkflowStepRef step,
        IGroupExecutionRepository executions,
        IWorkflowReader workflows,
        CancellationToken ct)
    {
        var execution = await executions.GetAsync(step.GroupExecutionId, ct)
            ?? throw new NotFoundException("GroupExecution", step.GroupExecutionId);

        var found = execution.FindStep(step.StepKey)
            ?? throw new OrchestratorDomainException($"Group '{execution.GroupKey}' has no step '{step.StepKey}'.");

        var workflow = await workflows.GetAsync(execution.WorkflowId, ct)
            ?? throw new NotFoundException("Workflow", execution.WorkflowId);

        if (workflow.FindAttempt(execution.Attempt) is not { IsRunning: true } && !found.IsEnded)
        {
            throw new OrchestratorDomainException(
                $"Attempt {execution.Attempt} of workflow '{workflow.Id}' has ended, so its steps record nothing more.");
        }

        return new WorkflowStepContext(execution, workflow);
    }
}

/// <summary>The step of a connection check whose answer a recording command writes.</summary>
/// <param name="AskedUpTo">When the check was made: the asks of its subject up to then are the ones it answers.</param>
internal sealed record CheckStepContext(GroupExecution Execution, string StepKey, DateTimeOffset AskedUpTo)
{
    public void Complete(StepReport report, Guid? byId) => Execution.CompleteStep(StepKey, report, byId);

    /// <summary>Marks the step that found nothing left to answer for: its subject was removed while it ran.</summary>
    public void MarkInactive(string reason, Guid? byId) => Execution.MarkStepInactive(StepKey, reason, byId);
}

/// <summary>Opens the check step a recording answers.</summary>
/// <remarks>
/// A recording names its step when a check made it, and names none when other work found the same thing. A group that
/// reached a target records what it found too (ADR018). Only a check's answer ends the asks it was made for.
/// </remarks>
internal sealed class CheckStepResolver(IGroupExecutionRepository executions, IWorkflowReader workflows)
{
    public async ValueTask<CheckStepContext?> OpenAsync(WorkflowStepRef? step, EntityRef subject, CancellationToken ct)
    {
        if (step is null)
            return null;

        var (execution, workflow) = await WorkflowStepContext.LoadAsync(step, executions, workflows, ct);

        if (workflow is not CheckConnectionWorkflow || !workflow.Subject.Equals(subject))
        {
            throw new OrchestratorDomainException(
                $"Step '{step.StepKey}' is not of a connection check of {subject.Type} '{subject.Id}'.");
        }

        return new CheckStepContext(execution, step.StepKey, workflow.CreatedAt);
    }

    /// <summary>
    /// Refuses unless <paramref name="step"/> may open a session on <paramref name="target"/>. It may when it belongs
    /// to a running check of that target, or to a running instance step group whose first step chose it (ADR011).
    /// </summary>
    public async ValueTask EnsureSessionAllowedAsync(WorkflowStepRef step, EntityRef target, CancellationToken ct)
    {
        var (execution, workflow) = await WorkflowStepContext.LoadAsync(step, executions, workflows, ct);

        if (workflow is not InstanceWorkflow)
        {
            await EnsureRunningAsync(step, target, ct);
            return;
        }

        if (execution.IsEnded || workflow.FindAttempt(execution.Attempt) is not { IsRunning: true })
        {
            throw new OrchestratorDomainException(
                $"Group '{execution.GroupKey}' of workflow '{workflow.Id}' has ended, so it cannot open a session.");
        }

        if (InstanceStepContext.ResolvedConfiguration(execution)?.UsesTarget(target) != true)
        {
            throw new OrchestratorDomainException(
                $"Group '{execution.GroupKey}' of workflow '{workflow.Id}' does not use {target.Type} '{target.Id}', so it "
                + "cannot open a session there. A group may only open sessions on the targets its first step chose.");
        }
    }

    /// <summary>
    /// Refuses unless <paramref name="step"/> belongs to a connection check of <paramref name="subject"/> whose attempt
    /// still runs. A check's session or material is issued only for such a step.
    /// </summary>
    public async ValueTask EnsureRunningAsync(WorkflowStepRef step, EntityRef subject, CancellationToken ct)
    {
        if (await OpenAsync(step, subject, ct) is not { } check
            || await workflows.GetAsync(check.Execution.WorkflowId, ct) is not { } workflow
            || workflow.FindAttempt(check.Execution.Attempt) is not { IsRunning: true })
        {
            throw new OrchestratorDomainException(
                $"Step '{step.StepKey}' is of a connection check that has ended, and is issued nothing more.");
        }
    }
}

/// <summary>A step a worker has begun.</summary>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record StartWorkflowStepCommand(Guid GroupExecutionId, string StepKey) : ICommand<StartWorkflowStepCommand>;

internal sealed class StartWorkflowStepCommandHandler(WorkflowStepMoves moves)
    : IRequestHandler<StartWorkflowStepCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(StartWorkflowStepCommand request, CancellationToken cancellationToken) =>
        moves.MoveAsync(new WorkflowStepRef(request.GroupExecutionId, request.StepKey),
            (execution, key, by) => execution.StartStep(key, by), cancellationToken);
}

/// <summary>A step that could not do its work, and why.</summary>
/// <param name="Error">Why the step stopped. A short reason shown beside the step, not its transcript.</param>
/// <param name="Output">
/// What the step printed before it stopped. It is used as the transcript only if no output reached the store while the
/// step ran (ADR013).
/// </param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record FailWorkflowStepCommand(Guid GroupExecutionId, string StepKey, string Error, string? Output = null)
    : ICommand<FailWorkflowStepCommand>;

internal sealed class FailWorkflowStepCommandHandler(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    StepTranscriptRecorder transcripts,
    ICurrentPrincipal principal) : IRequestHandler<FailWorkflowStepCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(FailWorkflowStepCommand request, CancellationToken cancellationToken)
    {
        var (execution, _) = await WorkflowStepContext.LoadAsync(
            new WorkflowStepRef(request.GroupExecutionId, request.StepKey), executions, workflows, cancellationToken);

        var step = execution.FindStep(request.StepKey)!;

        if (step.Status == StepStatus.Failed)
            return execution.Id;

        await transcripts.SealAsync(execution, step, request.Output, principal.PrincipalId, cancellationToken);

        execution.FailStep(request.StepKey, request.Error, principal.PrincipalId);
        return execution.Id;
    }
}

/// <summary>A step that nothing applied to when it was reached, and why. The step is marked, never removed.</summary>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record MarkWorkflowStepInactiveCommand(Guid GroupExecutionId, string StepKey, string Reason)
    : ICommand<MarkWorkflowStepInactiveCommand>;

internal sealed class MarkWorkflowStepInactiveCommandHandler(WorkflowStepMoves moves)
    : IRequestHandler<MarkWorkflowStepInactiveCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(MarkWorkflowStepInactiveCommand request, CancellationToken cancellationToken) =>
        moves.MoveAsync(new WorkflowStepRef(request.GroupExecutionId, request.StepKey),
            (execution, key, by) => execution.MarkStepInactive(key, request.Reason, by), cancellationToken);
}

/// <summary>A step whose worker went away. The step is retried inside the attempt.</summary>
/// <param name="RetryAt">When the worker that waits it out tries it again; null where the next try starts now.</param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
public sealed record InterruptWorkflowStepCommand(Guid GroupExecutionId, string StepKey, DateTimeOffset? RetryAt = null)
    : ICommand<InterruptWorkflowStepCommand>;

internal sealed class InterruptWorkflowStepCommandHandler(WorkflowStepMoves moves)
    : IRequestHandler<InterruptWorkflowStepCommand, ValueTask<Guid>>
{
    public ValueTask<Guid> Handle(InterruptWorkflowStepCommand request, CancellationToken cancellationToken) =>
        moves.MoveAsync(new WorkflowStepRef(request.GroupExecutionId, request.StepKey),
            (execution, key, by) => execution.InterruptStep(key, request.RetryAt, by), cancellationToken);
}

/// <summary>
/// Seals what a step printed into its transcript when the step ends, and records on the step where it is (ADR013).
/// </summary>
/// <remarks>
/// The transcript is sealed before the step changes status. This is safe if the change is then refused: nothing is
/// saved, the output chunks stay in the store, and the next successful attempt seals them again. A step that printed
/// nothing gets no transcript.
/// </remarks>
internal sealed class StepTranscriptRecorder(ITranscriptStore store)
{
    public async ValueTask SealAsync(
        GroupExecution execution,
        StepExecution step,
        string? fallback,
        Guid? byId,
        CancellationToken ct)
    {
        if (await store.SealAsync(step.Id, fallback, ct) is { } transcript)
            execution.SealStepTranscript(step.StepKey, transcript, byId);
    }
}

/// <summary>
/// Moves a step the generic way. The step is found and held to its attempt, and the aggregate moves it idempotently.
/// </summary>
internal sealed class WorkflowStepMoves(
    IGroupExecutionRepository executions,
    IWorkflowReader workflows,
    ICurrentPrincipal principal)
{
    public async ValueTask<Guid> MoveAsync(
        WorkflowStepRef step,
        Action<GroupExecution, string, Guid?> move,
        CancellationToken ct)
    {
        var (execution, _) = await WorkflowStepContext.LoadAsync(step, executions, workflows, ct);

        move(execution, step.StepKey, principal.PrincipalId);
        return execution.Id;
    }
}

/// <summary>
/// Removes one step's transcript under the retention policy, keeping its beginning and end on the step (ADR013).
/// </summary>
/// <remarks>
/// Idempotent by state: a step whose transcript has already gone is left as it is. Refused for a step that is not due.
/// The age is the Orchestrator's own setting, so the sweep cannot remove a transcript early by asking.
/// </remarks>
[RequiresPermission(InternalPermissionNames.Retention.Transcripts)]
public sealed record RemoveStepTranscriptCommand(Guid GroupExecutionId, string StepKey)
    : ICommand<RemoveStepTranscriptCommand>;

internal sealed class RemoveStepTranscriptCommandHandler(
    IGroupExecutionRepository executions,
    ITranscriptStore transcripts,
    TranscriptRetention retention,
    TimeProvider clock) : IRequestHandler<RemoveStepTranscriptCommand, ValueTask<Guid>>
{
    public async ValueTask<Guid> Handle(RemoveStepTranscriptCommand request, CancellationToken cancellationToken)
    {
        var execution = await executions.GetAsync(request.GroupExecutionId, cancellationToken)
            ?? throw new NotFoundException("GroupExecution", request.GroupExecutionId);
        var step = execution.FindStep(request.StepKey)
            ?? throw new NotFoundException("Step", request.StepKey);

        if (step.TranscriptRemovedAt is not null)
            return execution.Id;

        var now = clock.GetUtcNow();

        // Read before the domain is asked, because it is what the step keeps — and only where the step is due, so a
        // refused request reads nothing. The domain still decides; this only avoids reading for a refusal.
        var excerpt = step.Transcript is { } transcript
                      && execution.IsStepTranscriptDue(request.StepKey, retention.KeptFor, now)
            ? await transcripts.ExcerptAsync(step.Id, transcript, cancellationToken)
            : new TranscriptExcerpt(string.Empty, string.Empty);

        execution.RemoveStepTranscript(request.StepKey, excerpt, retention.KeptFor, now);

        // After the domain agreed, so a refusal removes nothing.
        await transcripts.DiscardAsync(step.Id, step.Transcript?.Reference, cancellationToken);

        return execution.Id;
    }
}
