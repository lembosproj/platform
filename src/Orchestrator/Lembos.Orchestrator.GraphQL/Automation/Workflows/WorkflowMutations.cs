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
    public static Task<IdPayload> StartWorkflowStepAsync(
        StartWorkflowStepCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<StartWorkflowStepCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<FailWorkflowStepCommand>]
    public static Task<IdPayload> FailWorkflowStepAsync(
        FailWorkflowStepCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<FailWorkflowStepCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<MarkWorkflowStepInactiveCommand>]
    public static Task<IdPayload> MarkWorkflowStepInactiveAsync(
        MarkWorkflowStepInactiveCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<MarkWorkflowStepInactiveCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<ResolveInstanceConfigurationCommand>]
    public static Task<IdPayload> ResolveInstanceConfigurationAsync(
        ResolveInstanceConfigurationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<ResolveInstanceConfigurationCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<CompleteWorkflowStepCommand>]
    public static Task<IdPayload> CompleteWorkflowStepAsync(
        CompleteWorkflowStepCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<CompleteWorkflowStepCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<RecordPlanCommand>]
    public static Task<IdPayload> RecordPlanAsync(
        RecordPlanCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordPlanCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<RecordDriftCommand>]
    public static Task<IdPayload> RecordDriftAsync(
        RecordDriftCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordDriftCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<StartDueDriftCheckCommand>]
    public static Task<IdPayload> StartDueDriftCheckAsync(
        StartDueDriftCheckCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<StartDueDriftCheckCommand, Guid?>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<ForgetDriftChecksCommand>]
    public static Task<CountPayload> ForgetDriftChecksAsync(
        ForgetDriftChecksCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<ForgetDriftChecksCommand, int>(input, cancellationToken),
            CountPayload.Of,
            CountPayload.Refused);

    [Operation<EvaluateInstancePolicyCommand>]
    public static Task<IdPayload> EvaluateInstancePolicyAsync(
        EvaluateInstancePolicyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<EvaluateInstancePolicyCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<InterruptWorkflowStepCommand>]
    public static Task<IdPayload> InterruptWorkflowStepAsync(
        InterruptWorkflowStepCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<InterruptWorkflowStepCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<RecordApplyCommand>]
    public static Task<IdPayload> RecordApplyAsync(
        RecordApplyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordApplyCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<RecordDiffCommand>]
    public static Task<IdPayload> RecordDiffAsync(
        RecordDiffCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordDiffCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<StartApplyCommand>]
    public static Task<StartApplyPayload> StartApplyAsync(
        StartApplyCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<StartApplyCommand, bool>(input, cancellationToken),
            StartApplyPayload.Of,
            StartApplyPayload.Refused);

    [Operation<RecordOutputsCommand>]
    public static Task<IdPayload> RecordOutputsAsync(
        RecordOutputsCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RecordOutputsCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<DecommissionInstanceCommand>]
    public static Task<IdPayload> DecommissionInstanceAsync(
        DecommissionInstanceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<DecommissionInstanceCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<MarkGroupCancelledCommand>]
    public static Task<IdPayload> MarkGroupCancelledAsync(
        MarkGroupCancelledCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<MarkGroupCancelledCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    // ── What people do to a group ──

    [Operation<DecideWorkflowStepCommand>]
    public static Task<IdPayload> DecideWorkflowStepAsync(
        DecideWorkflowStepCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<DecideWorkflowStepCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<DecideDestinationCommand>]
    public static Task<IdPayload> DecideDestinationAsync(
        DecideDestinationCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<DecideDestinationCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<RetryWorkflowCommand>]
    public static Task<IdPayload> RetryWorkflowAsync(
        RetryWorkflowCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RetryWorkflowCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<CancelGroupExecutionCommand>]
    public static Task<IdPayload> CancelGroupExecutionAsync(
        CancelGroupExecutionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<CancelGroupExecutionCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    /// <summary>
    /// Skips the grace a teardown waits out before it destroys a component's or a resource's placement, so the destroy
    /// is planned now. The reason is kept on the step and in the audit log, and decommission policy still judges the
    /// destroy. Returns the group execution's id.
    /// </summary>
    [Operation<SkipGraceCommand>]
    public static Task<IdPayload> SkipGraceAsync(
        SkipGraceCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<SkipGraceCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    // ── Sweeps ──

    [Operation<SettleQuietGroupExecutionCommand>]
    public static Task<IdPayload> SettleQuietGroupExecutionAsync(
        SettleQuietGroupExecutionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<SettleQuietGroupExecutionCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);

    [Operation<RemoveStepTranscriptCommand>]
    public static Task<IdPayload> RemoveStepTranscriptAsync(
        RemoveStepTranscriptCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RemoveStepTranscriptCommand, Guid>(input, cancellationToken),
            IdPayload.Of,
            IdPayload.Refused);
}

public sealed record StartApplyPayload(bool? MayApply, IReadOnlyList<IMutationError> Errors) : IInternalPayload
{
    internal static StartApplyPayload Of(bool mayApply) => new(mayApply, []);

    internal static StartApplyPayload Refused(IReadOnlyList<IMutationError> errors) => new(null, errors);
}
