using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Automation.Workflows;

/// <summary>
/// The Worker's reports on a workflow's steps, and what people and sweeps do to a group. One set serves every workflow
/// type (ADR012). Most return the group execution's id.
/// </summary>
[MutationType]
public static partial class WorkflowMutations
{
    [Operation<StartWorkflowStepCommand>]
    public static async Task<Guid> StartWorkflowStepAsync(
        StartWorkflowStepCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<StartWorkflowStepCommand, Guid>(input, cancellationToken);

    [Operation<FailWorkflowStepCommand>]
    public static async Task<Guid> FailWorkflowStepAsync(
        FailWorkflowStepCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<FailWorkflowStepCommand, Guid>(input, cancellationToken);

    [Operation<MarkWorkflowStepInactiveCommand>]
    public static async Task<Guid> MarkWorkflowStepInactiveAsync(
        MarkWorkflowStepInactiveCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<MarkWorkflowStepInactiveCommand, Guid>(input, cancellationToken);

    [Operation<ResolveInstanceConfigurationCommand>]
    public static async Task<Guid> ResolveInstanceConfigurationAsync(
        ResolveInstanceConfigurationCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ResolveInstanceConfigurationCommand, Guid>(input, cancellationToken);

    [Operation<CompleteWorkflowStepCommand>]
    public static async Task<Guid> CompleteWorkflowStepAsync(
        CompleteWorkflowStepCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<CompleteWorkflowStepCommand, Guid>(input, cancellationToken);

    [Operation<RecordPlanCommand>]
    public static async Task<Guid> RecordPlanAsync(
        RecordPlanCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordPlanCommand, Guid>(input, cancellationToken);

    [Operation<RecordDriftCommand>]
    public static async Task<Guid> RecordDriftAsync(
        RecordDriftCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordDriftCommand, Guid>(input, cancellationToken);

    [Operation<StartDueDriftCheckCommand>]
    public static async Task<Guid?> StartDueDriftCheckAsync(
        StartDueDriftCheckCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<StartDueDriftCheckCommand, Guid?>(input, cancellationToken);

    [Operation<ForgetDriftChecksCommand>]
    public static async Task<int> ForgetDriftChecksAsync(
        ForgetDriftChecksCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<ForgetDriftChecksCommand, int>(input, cancellationToken);

    [Operation<EvaluateInstancePolicyCommand>]
    public static async Task<Guid> EvaluateInstancePolicyAsync(
        EvaluateInstancePolicyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<EvaluateInstancePolicyCommand, Guid>(input, cancellationToken);

    [Operation<InterruptWorkflowStepCommand>]
    public static async Task<Guid> InterruptWorkflowStepAsync(
        InterruptWorkflowStepCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<InterruptWorkflowStepCommand, Guid>(input, cancellationToken);

    [Operation<RecordApplyCommand>]
    public static async Task<Guid> RecordApplyAsync(
        RecordApplyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordApplyCommand, Guid>(input, cancellationToken);

    [Operation<RecordDiffCommand>]
    public static async Task<Guid> RecordDiffAsync(
        RecordDiffCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordDiffCommand, Guid>(input, cancellationToken);

    [Operation<StartApplyCommand>]
    public static async Task<bool> StartApplyAsync(
        StartApplyCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<StartApplyCommand, bool>(input, cancellationToken);

    [Operation<RecordOutputsCommand>]
    public static async Task<Guid> RecordOutputsAsync(
        RecordOutputsCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RecordOutputsCommand, Guid>(input, cancellationToken);

    [Operation<DecommissionInstanceCommand>]
    public static async Task<Guid> DecommissionInstanceAsync(
        DecommissionInstanceCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<DecommissionInstanceCommand, Guid>(input, cancellationToken);

    [Operation<MarkGroupCancelledCommand>]
    public static async Task<Guid> MarkGroupCancelledAsync(
        MarkGroupCancelledCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<MarkGroupCancelledCommand, Guid>(input, cancellationToken);

    // ── What people do to a group ──

    [Operation<DecideWorkflowStepCommand>]
    public static async Task<Guid> DecideWorkflowStepAsync(
        DecideWorkflowStepCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<DecideWorkflowStepCommand, Guid>(input, cancellationToken);

    [Operation<DecideDestinationCommand>]
    public static async Task<Guid> DecideDestinationAsync(
        DecideDestinationCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<DecideDestinationCommand, Guid>(input, cancellationToken);

    [Operation<RetryWorkflowCommand>]
    public static async Task<Guid> RetryWorkflowAsync(
        RetryWorkflowCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RetryWorkflowCommand, Guid>(input, cancellationToken);

    [Operation<CancelGroupExecutionCommand>]
    public static async Task<Guid> CancelGroupExecutionAsync(
        CancelGroupExecutionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<CancelGroupExecutionCommand, Guid>(input, cancellationToken);

    // ── Sweeps ──

    [Operation<SettleQuietGroupExecutionCommand>]
    public static async Task<Guid> SettleQuietGroupExecutionAsync(
        SettleQuietGroupExecutionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<SettleQuietGroupExecutionCommand, Guid>(input, cancellationToken);

    [Operation<RemoveStepTranscriptCommand>]
    public static async Task<Guid> RemoveStepTranscriptAsync(
        RemoveStepTranscriptCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RemoveStepTranscriptCommand, Guid>(input, cancellationToken);
}
