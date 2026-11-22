using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// What a policy asks of an intent it covers before it may go ahead: a number of distinct people agreeing to it, from
/// the groups its scope draws on.
/// </summary>
/// <remarks>
/// A requirement the work collects, not a fact a rule compares: nobody has agreed when policy is judged. It names no
/// principal (ADR006).
/// </remarks>
public sealed class PolicyApprovalRequirement : ValueObject
{
    public const int MaxApprovers = 5;

    /// <summary>How many distinct people have to agree. Never the requester.</summary>
    public int Approvers { get; private set; }

    public ApproverScope Scope { get; private set; }

    // EF Core
    private PolicyApprovalRequirement() { }

    public PolicyApprovalRequirement(int approvers, ApproverScope scope = ApproverScope.OwningGroupAndAbove)
    {
        if (approvers is < 1 or > MaxApprovers)
        {
            throw new OrchestratorDomainException(
                $"A policy asks for between 1 and {MaxApprovers} approvers, not {approvers}.");
        }

        if (!Enum.IsDefined(scope))
            throw new OrchestratorDomainException($"Invalid approver scope '{scope}'.");

        Approvers = approvers;
        Scope = scope;
    }

    public override string ToString() =>
        $"{(Approvers == 1 ? "1 approver" : $"{Approvers} approvers")} from {Scope.Groups()}";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Approvers;
        yield return Scope;
    }
}
