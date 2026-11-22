using System.Text.Json;
using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.AuditLogs;

namespace Lembos.Orchestrator.Application.Automation.Workflows;

/// <summary>
/// Which drift checks retention removes now (<see cref="DriftCheckRetention"/>). At each placement, these are the
/// checks older than its latest three that told nobody of drift and are not the check behind what its page shows.
/// </summary>
/// <remarks>
/// Which checks told of drift is read from the audit trail, where each <c>WorkloadInstanceDriftDetected</c> names the
/// check that found the drift. A notification and a webhook link to that check.
/// </remarks>
internal sealed class DriftCheckHistory(
    IGroupExecutionReadStore executions,
    IAuditLogReadStore trail,
    IWorkloadInstanceReader instances)
{
    /// <param name="instanceIds">The placements to look at. Every placement where none are given.</param>
    public async Task<IReadOnlyList<DriftCheckRetention.Check>> RemovedAsync(
        IReadOnlyCollection<Guid>? instanceIds, CancellationToken ct)
    {
        // Narrowed to placements with more checks than are always kept: no other can lose one.
        var placements = (await executions.ListDriftCheckExecutionsAsync(instanceIds, ct))
            .GroupBy(execution => execution.InstanceId)
            .Where(placement => placement.Select(execution => execution.WorkflowId).Distinct().Count() > DriftCheckRetention.LatestKept)
            .ToList();

        if (placements.Count == 0)
            return [];

        var told = (await trail.ListPayloadsAsync(
                [.. placements.Select(placement => placement.Key)], WorkloadInstanceDriftDetectedDomainEvent.Name, ct))
            .Select(payload => JsonSerializer.Deserialize<WorkloadInstanceDriftDetectedDomainEvent>(payload, AuditLog.PayloadJson)?.CheckId)
            .OfType<Guid>()
            .ToHashSet();

        List<DriftCheckRetention.Check> removed = [];

        foreach (var placement in placements)
        {
            var current = (await instances.GetAsync(placement.Key, ct))?.DriftFinding?.MadeBy.Id;
            var checks = placement
                .GroupBy(execution => execution.WorkflowId)
                .Select(check => new DriftCheckRetention.Check(
                    check.Key,
                    [.. check.Select(execution => execution.GroupExecutionId)],
                    check.Min(execution => execution.MadeAt),
                    check.All(execution => execution.EndedAt is not null)));

            removed.AddRange(DriftCheckRetention.Removed(checks, told, current));
        }

        return [.. removed.OrderBy(check => check.MadeAt)];
    }
}

/// <summary>
/// The drift checks that retention removes now, oldest first (ADR005). The Worker's sweep asks to remove these. The
/// rule is the Orchestrator's, and the command that removes them asks it again, so asking cannot remove a kept check.
/// </summary>
[RequiresPermission(InternalPermissionNames.Retention.DriftChecks)]
public sealed record ListDriftChecksPastRetentionQuery(int Take = Paging.DefaultPageSize)
    : IQuery<ListDriftChecksPastRetentionQuery, IReadOnlyList<Guid>>;

internal sealed class ListDriftChecksPastRetentionQueryHandler(DriftCheckHistory history)
    : IRequestHandler<ListDriftChecksPastRetentionQuery, ValueTask<IReadOnlyList<Guid>>>
{
    public async ValueTask<IReadOnlyList<Guid>> Handle(ListDriftChecksPastRetentionQuery request, CancellationToken cancellationToken) =>
    [
        .. (await history.RemovedAsync(null, cancellationToken))
            .Take(Math.Clamp(request.Take, 1, Paging.DefaultPageSize))
            .Select(check => check.WorkflowId)
    ];
}

/// <summary>
/// Removes drift checks retention no longer keeps (<see cref="DriftCheckRetention"/>), each with its attempts, groups,
/// steps and transcripts. Returns how many it removed.
/// </summary>
/// <remarks>
/// Idempotent by state: a check already removed is not found. A check that the rule keeps is left as it is: one that is
/// now among its placement's latest three, or one that told of drift. So the sweep cannot remove a check that retention
/// did not list. A removed check's audit entries stay, so a link to it can still say it was removed
/// (<see cref="GetRemovedWorkflowQuery"/>).
/// </remarks>
[RequiresPermission(InternalPermissionNames.Retention.DriftChecks)]
public sealed record ForgetDriftChecksCommand(IReadOnlyList<Guid> WorkflowIds) : ICommand<ForgetDriftChecksCommand, int>;

internal sealed class ForgetDriftChecksCommandHandler(
    IWorkflowRepository workflows,
    IGroupExecutionRepository executions,
    ITranscriptStore transcripts,
    DriftCheckHistory history) : IRequestHandler<ForgetDriftChecksCommand, ValueTask<int>>
{
    public async ValueTask<int> Handle(ForgetDriftChecksCommand request, CancellationToken cancellationToken)
    {
        List<DriftCheckWorkflow> asked = [];

        foreach (var id in request.WorkflowIds.Distinct())
        {
            if (await workflows.GetAsync(id, cancellationToken) is DriftCheckWorkflow check)
                asked.Add(check);
        }

        if (asked.Count == 0)
            return 0;

        var removed = (await history.RemovedAsync(
                [.. asked.SelectMany(check => check.InstanceStepGroups).Select(group => group.RequireInstance().Id).Distinct()],
                cancellationToken))
            .Select(check => check.WorkflowId)
            .ToHashSet();

        var count = 0;

        foreach (var check in asked.Where(check => removed.Contains(check.Id)))
        {
            foreach (var attempt in check.Attempts)
            {
                foreach (var execution in await executions.ListForAttemptAsync(check.Id, attempt.Sequence, cancellationToken))
                {
                    foreach (var step in execution.Steps)
                        await transcripts.DiscardAsync(step.Id, step.Transcript?.Reference, cancellationToken);
                }
            }

            workflows.Remove(check);
            count++;
        }

        return count;
    }
}

/// <summary>A workflow that is no longer kept: what it was, when it was made, and why it was removed.</summary>
/// <param name="Why">Why it was removed, in a sentence for the person who followed a link to it.</param>
public sealed record RemovedWorkflowDto(Guid Id, WorkflowType Type, DateTimeOffset MadeAt, string Why);

/// <summary>
/// A workflow that a link leads to and that is no longer kept: what it was and why it was removed (ADR005). Null where
/// it is kept, or where the trail does not say it ever existed. A link from a notification or a webhook then says that
/// the workflow was removed, rather than that it was never there.
/// </summary>
/// <remarks>
/// Read from the audit trail, which keeps a workflow's entries after the workflow itself has been removed, until the
/// trail's own retention removes them too.
/// </remarks>
[RequiresPermission(PermissionNames.AutomationWorkflowsRead)]
public sealed record GetRemovedWorkflowQuery(Guid Id) : IQuery<GetRemovedWorkflowQuery, RemovedWorkflowDto?>;

internal sealed class GetRemovedWorkflowQueryHandler(IWorkflowReader workflows, IAuditLogReadStore trail)
    : IRequestHandler<GetRemovedWorkflowQuery, ValueTask<RemovedWorkflowDto?>>
{
    public async ValueTask<RemovedWorkflowDto?> Handle(GetRemovedWorkflowQuery request, CancellationToken cancellationToken)
    {
        if (await workflows.GetAsync(request.Id, cancellationToken) is not null)
            return null;

        var made = (await trail.GetForEntityAsync(request.Id, cancellationToken))
            .Where(entry => entry.PayloadType == typeof(WorkflowCreatedDomainEvent).FullName && entry.Payload is not null)
            .Select(entry => (Entry: entry, Created: JsonSerializer.Deserialize<WorkflowCreatedDomainEvent>(entry.Payload!, AuditLog.PayloadJson)))
            .FirstOrDefault(found => found.Created is not null);

        if (made.Created is not { } created || !Enum.TryParse<WorkflowType>(created.Type, out var type))
            return null;

        return new RemovedWorkflowDto(
            request.Id,
            type,
            made.Entry.Timestamp,
            type == WorkflowType.DriftCheck ? DriftCheckRetention.Why : "It is no longer kept.");
    }
}
