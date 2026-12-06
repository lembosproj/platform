using DispatchR.Abstractions.Send;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Common;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

namespace Lembos.Orchestrator.Application.Governance.Policies;

/// <summary>Work that waits now for a policy's approvals, which suspending or archiving the policy releases.</summary>
/// <param name="StillWaitsFor">The other policies it would still wait for, by name. Empty where it would go on.</param>
public sealed record PolicyWaitingWorkDto(GroupExecutionSummaryDto Work, IReadOnlyList<string> StillWaitsFor)
{
    /// <summary>Whether the work goes on once the policy stops gating work: no other policy still waits.</summary>
    public bool GoesOn => StillWaitsFor.Count == 0;
}

/// <summary>The work waiting for <see cref="Id"/>'s approvals, as the person about to suspend or archive it reads it.</summary>
/// <remarks>
/// Asked of whoever may suspend or archive the policy, because releasing that work is theirs to decide. The work may be
/// any group's, so a reader who may only read the policy is not told of it.
/// </remarks>
[RequiresPermission(PermissionNames.GovernancePoliciesArchive)]
public sealed record GetPolicyWaitingWorkQuery(Guid Id) : IQuery<GetPolicyWaitingWorkQuery, IReadOnlyList<PolicyWaitingWorkDto>>;

internal sealed class GetPolicyWaitingWorkQueryHandler(IGroupExecutionReader executions, IGroupExecutionReadStore summaries)
    : IRequestHandler<GetPolicyWaitingWorkQuery, ValueTask<IReadOnlyList<PolicyWaitingWorkDto>>>
{
    public async ValueTask<IReadOnlyList<PolicyWaitingWorkDto>> Handle(
        GetPolicyWaitingWorkQuery request, CancellationToken cancellationToken)
    {
        // Narrowed to waiting policy steps in SQL; which of them wait for this policy is each group's to say.
        var waiting = (await executions.ListWaitingForApprovalAsync(cancellationToken))
            .Select(execution => (execution.Id, Others: execution.StillOwedBeside(request.Id)))
            .Where(entry => entry.Others is not null)
            .ToList();

        if (waiting.Count == 0)
            return [];

        var rows = await summaries.GetSummariesAsync([.. waiting.Select(entry => entry.Id)], cancellationToken);

        return
        [
            .. waiting
                .Where(entry => rows.ContainsKey(entry.Id))
                .Select(entry => new PolicyWaitingWorkDto(rows[entry.Id], entry.Others!))
                .OrderBy(row => row.Work.ReachedAt)
        ];
    }
}
