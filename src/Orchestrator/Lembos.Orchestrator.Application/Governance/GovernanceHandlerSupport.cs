using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Application.Mapping;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Governance;

internal static class GovernanceHandlerSupport
{
    // ── Policy shapes ──

    internal static PolicyScope? ToScope(PolicyScopeDto? scope)
    {
        if (scope is null)
            return null;

        var specific = scope.SpecificEntities is null or []
            ? null
            : scope.SpecificEntities.Select(ParseRef).ToList();

        return new PolicyScope(scope.EntityTypes, specific);
    }

    internal static PolicyApprovalRequirement? ToApproval(PolicyApprovalRequirementDto? approval) =>
        approval is null
            ? null
            : new PolicyApprovalRequirement(
                approval.Approvers,
                approval.Scope is null
                    ? ApproverScope.OwningGroupAndAbove
                    : RequestMapping.ToEnum<ApproverScope>(approval.Scope, "approver scope"));

    internal static ReleaseQueueDiscipline? ToReleaseQueue(string? releaseQueue) =>
        releaseQueue is null ? null : RequestMapping.ToEnum<ReleaseQueueDiscipline>(releaseQueue, "release queue");

    private static EntityRef ParseRef(string value)
    {
        if (!EntityRef.TryParse(value, out var reference))
            throw new OrchestratorDomainException(
                $"'{value}' is not a valid entity reference. Expected 'type:id', e.g. 'component:{Guid.Empty}'.");
        return reference;
    }
}
