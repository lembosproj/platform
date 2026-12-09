using DispatchR;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Execution;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Application.Abstractions;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Credentials;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.ExecutionTargets;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.WorkflowTriggers;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// Makes the connection check that a subject asked for (ADR018). The check is laid out from the subject as it is now,
/// with its first attempt open and a group execution per group. Null when no check is made.
/// </summary>
/// <remarks>
/// <para>
/// <b>One check at a time per subject.</b> While one check runs, a new ask waits. An answer closes only the asks made
/// before its check was made, so the new ask stays open after that check. This command is sent again when the check
/// ends. An ask that the latest check was already made for belongs to that check: the check answers it, or the ask is
/// closed when the check ends. It is never checked twice. This also keeps a check that could not run from being made
/// again and again. Whether to retry it is a person's decision.
/// </para>
/// <para>
/// <b>Nothing to check, nothing made:</b> a target that was removed or decommissioned, a credential that was removed,
/// or a version that was removed or names no artifact yet. The ask of a subject that still exists is closed, so it
/// never reads as an answer that is still coming.
/// </para>
/// </remarks>
/// <param name="Subject">
/// A <c>ConnectionCheckSubject</c>: <c>ExecutionTarget</c>, <c>Credential</c> or <c>BlueprintVersion</c>.
/// </param>
[RequiresPermission(InternalPermissionNames.Execution.Workflows)]
internal sealed record StartConnectionCheckCommand([property: AcceptedValues(typeof(ConnectionCheckSubject))] string Subject, Guid SubjectId)
    : ICommand<StartConnectionCheckCommand, Guid?>;

internal sealed class StartConnectionCheckCommandHandler(
    IWorkflowRepository workflows,
    IGroupExecutionRepository executions,
    CheckedSubjectResolver subjects,
    ICurrentPrincipal principal) : IRequestHandler<StartConnectionCheckCommand, ValueTask<Guid?>>
{
    public async ValueTask<Guid?> Handle(StartConnectionCheckCommand request, CancellationToken cancellationToken)
    {
        var type = RequestMapping.ToEnum<ConnectionCheckSubject>(request.Subject, "check subject");

        if (await subjects.FindAsync(type, request.SubjectId, cancellationToken) is not { } subject)
            return null;

        var latest = await workflows.GetLatestAsync(WorkflowType.CheckConnection, subject.Ref, cancellationToken);

        if (latest is { IsRunning: true }
            || subject.RequestedAt is not { } askedAt
            || !Workflow.Waits(askedAt, latest))
            return null;

        // Made as whoever asked, so the check reads as theirs; the platform's where it asked itself.
        var askedBy = subject.RequestedById ?? principal.PrincipalId;

        if (subject.Check(askedBy) is not { } check)
        {
            subject.CloseRequests(askedAt);
            return null;
        }

        workflows.Add(check);

        foreach (var group in check.Groups)
            executions.Add(new GroupExecution(check, check.LatestAttempt!, group, askedBy));

        return check.Id;
    }
}

/// <summary>A subject of connection checks, as the commands that make and end its checks see it.</summary>
/// <param name="RequestedAt">Its latest ask that no answer has closed.</param>
/// <param name="Check">Lays out its check from the subject as it is now. Null when there is nothing to check.</param>
/// <param name="CloseRequests">Closes its asks up to a time, answered or not.</param>
/// <param name="RequestedById">Who made its latest ask. Null where the platform made it.</param>
internal sealed record CheckedSubjectContext(
    EntityRef Ref,
    DateTimeOffset? RequestedAt,
    Func<Guid?, CheckConnectionWorkflow?> Check,
    Action<DateTimeOffset> CloseRequests,
    Guid? RequestedById = null);

/// <summary>
/// Finds the subject of a connection check: an execution target, a credential or a blueprint version.
/// </summary>
internal sealed class CheckedSubjectResolver(
    IExecutionTargetRepository targets,
    ICredentialRepository credentials,
    IBlueprintRepository blueprints)
{
    public async ValueTask<CheckedSubjectContext?> FindAsync(ConnectionCheckSubject subject, Guid id, CancellationToken ct)
    {
        switch (subject)
        {
            case ConnectionCheckSubject.ExecutionTarget:
                if (await targets.GetAsync(id, ct) is not { } target)
                    return null;

                return new CheckedSubjectContext(
                    target.ToRef(),
                    CheckConnectionWorkflow.RequestedAt(target),
                    by => target.Status == ExecutionTargetStatus.Decommissioned ? null : CheckConnectionWorkflow.For(target, by),
                    target.CloseCheckRequests,
                    target.CheckRequestedById);

            case ConnectionCheckSubject.Credential:
                if (await credentials.GetAsync(id, ct) is not { } credential)
                    return null;

                return new CheckedSubjectContext(
                    credential.ToRef(),
                    CheckConnectionWorkflow.RequestedAt(credential),
                    by => CheckConnectionWorkflow.For(credential, by),
                    credential.CloseCheckRequests,
                    credential.CheckRequestedById);

            case ConnectionCheckSubject.BlueprintVersion:
                // Through its blueprint: closing an ask is the root's to announce.
                if (await blueprints.GetVersionByIdAsync(id, ct) is not { } found
                    || await blueprints.GetAsync(found.BlueprintId, ct) is not { } blueprint
                    || blueprint.FindVersion(id) is not { } version)
                    return null;

                return new CheckedSubjectContext(
                    EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, version.Id),
                    CheckConnectionWorkflow.RequestedAt(version),
                    by => CheckConnectionWorkflow.For(version, by),
                    upTo => blueprint.CloseVersionCheckRequests(version.Id, upTo),
                    version.CheckRequestedById);

            default:
                return null;
        }
    }

    /// <summary>The subject a check was made for.</summary>
    public ValueTask<CheckedSubjectContext?> FindAsync(EntityRef subject, CancellationToken ct) => subject.Type switch
    {
        InfrastructureEntityTypes.ExecutionTarget => FindAsync(ConnectionCheckSubject.ExecutionTarget, subject.Id, ct),
        InfrastructureEntityTypes.Credential => FindAsync(ConnectionCheckSubject.Credential, subject.Id, ct),
        InfrastructureEntityTypes.BlueprintVersion => FindAsync(ConnectionCheckSubject.BlueprintVersion, subject.Id, ct),
        _ => ValueTask.FromResult<CheckedSubjectContext?>(null)
    };
}

/// <summary>
/// Makes a subject's connection check, in this service: the work only reads this service's own state and decides.
/// </summary>
internal sealed class StartConnectionCheckTrigger(IMediator mediator, ActingAsPlatform acting) : ILocalTriggerHandler
{
    public string WorkflowType => PlatformWorkflows.StartConnectionCheck;

    public async Task HandleAsync(object argument, CancellationToken cancellationToken)
    {
        var request = (StartConnectionCheckRequest)argument;

        acting.TurnOn();

        await mediator.Send(new StartConnectionCheckCommand(request.Subject.ToString(), request.SubjectId), cancellationToken);
    }
}
