using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>The result of evaluating one policy version against work at an instance.</summary>
/// <remarks>
/// <see cref="RuleSummary"/> is copied from the version, so a deployment's history reads without loading it. It cannot
/// drift, because the version is immutable.
/// </remarks>
public class PolicyEvaluation : ValueObject
{
    public Guid PolicyId { get; private set; }

    /// <summary>The exact version whose rules produced <see cref="Outcome"/>.</summary>
    public Guid PolicyVersionId { get; private set; }

    /// <summary>The policy's name at evaluation time.</summary>
    public string PolicyName { get; private set; } = null!;

    public PolicyEvaluationPhase EvaluationPhase { get; private set; }

    public PolicyEnforcement Enforcement { get; private set; }

    public string RuleSummary { get; private set; } = null!;
    public PolicyOutcome Outcome { get; private set; }
    public string? Message { get; private set; }

    /// <summary>
    /// Whether the version could not be decided: a rule's fact was not supplied, or it delegates to an evaluator that
    /// was not consulted. Recorded as <see cref="PolicyOutcome.Fail"/>, and it blocks whatever
    /// <see cref="Enforcement"/> says. The enforcement stays the version's own, so the record never claims a mode the
    /// version did not have.
    /// </summary>
    public bool Undecided { get; private set; }

    /// <summary>How many distinct people the version asked to agree to the work. Zero asks for nobody.</summary>
    public int RequiredApprovals { get; private set; }

    /// <summary>The groups the approvers come from. Null when nobody is asked to agree.</summary>
    public ApproverScope? ApproverScope { get; private set; }

    // EF Core
    private PolicyEvaluation() { }

    public PolicyEvaluation(
        Guid policyId,
        Guid policyVersionId,
        string policyName,
        PolicyEvaluationPhase evaluationPhase,
        PolicyEnforcement enforcement,
        string ruleSummary,
        PolicyOutcome outcome,
        string? message,
        bool undecided = false,
        int requiredApprovals = 0,
        ApproverScope? approverScope = null)
    {
        if (policyId == Guid.Empty)
            throw new OrchestratorDomainException("Policy ID is required.");
        if (policyVersionId == Guid.Empty)
            throw new OrchestratorDomainException(
                "Policy version ID is required — an evaluation that cannot name the version it ran " +
                "cannot be reconstructed later.");
        if (string.IsNullOrWhiteSpace(policyName))
            throw new OrchestratorDomainException("Policy name is required.");
        if (!Enum.IsDefined(evaluationPhase))
            throw new OrchestratorDomainException($"Invalid evaluation phase '{evaluationPhase}'.");
        if (!Enum.IsDefined(enforcement))
            throw new OrchestratorDomainException($"Invalid enforcement '{enforcement}'.");
        if (!Enum.IsDefined(outcome))
            throw new OrchestratorDomainException($"Invalid outcome '{outcome}'.");
        if (undecided && outcome != PolicyOutcome.Fail)
            throw new OrchestratorDomainException("An undecided policy is recorded as a failure.");
        if (requiredApprovals < 0)
            throw new OrchestratorDomainException("A policy cannot ask for a negative number of approvers.");
        if (approverScope is { } scope && !Enum.IsDefined(scope))
            throw new OrchestratorDomainException($"Invalid approver scope '{scope}'.");

        PolicyId = policyId;
        PolicyVersionId = policyVersionId;
        PolicyName = policyName;
        EvaluationPhase = evaluationPhase;
        Enforcement = enforcement;
        RuleSummary = ruleSummary ?? string.Empty;
        Outcome = outcome;
        Message = message;
        Undecided = undecided;
        RequiredApprovals = requiredApprovals;
        ApproverScope = requiredApprovals > 0 ? approverScope ?? Core.Governance.ApproverScope.OwningGroupAndAbove : null;
    }

    /// <summary>
    /// Builds an evaluation from the version that produced it, so the recorded phase, enforcement and summary cannot
    /// disagree with the version.
    /// </summary>
    public static PolicyEvaluation For(
        Policy policy,
        PolicyVersion version,
        PolicyOutcome outcome,
        string? message,
        bool undecided = false,
        PolicyApprovalRequirement? approval = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(version);

        if (version.OwnerEntityId != policy.Id)
            throw new OrchestratorDomainException(
                "The policy version does not belong to the policy being evaluated.");

        // Who has to agree is the version's, for this outcome, so the record cannot disagree with it.
        approval ??= undecided ? null : version.ApprovalFor(outcome switch
        {
            PolicyOutcome.Pass => PolicyDecisionOutcome.Allowed,
            PolicyOutcome.Warn => PolicyDecisionOutcome.Warned,
            _ => version.Enforcement == PolicyEnforcement.Enforce
                ? PolicyDecisionOutcome.Denied
                : PolicyDecisionOutcome.Warned
        });

        return new PolicyEvaluation(
            policy.Id,
            version.Id,
            policy.Name.ToString(),
            version.EvaluationPhase,
            version.Enforcement,
            version.Summarize(),
            outcome,
            message,
            undecided,
            approval?.Approvers ?? 0,
            approval?.Scope);
    }

    /// <summary>
    /// Whether this outcome stops the work. Only Enforce blocks a violation. An <see cref="Undecided"/> version blocks
    /// in every mode.
    /// </summary>
    public bool IsBlocking =>
        Undecided || (Outcome == PolicyOutcome.Fail && Enforcement == PolicyEnforcement.Enforce);

    /// <summary>
    /// Whether people must agree before the work goes on: the version asks for approvers, or a warn-mode finding needs
    /// somebody to read it.
    /// </summary>
    public bool RequiresApproval => RequiredApprovals > 0;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return PolicyId;
        yield return PolicyVersionId;
        yield return EvaluationPhase;
        yield return Outcome;
        yield return Message;
        yield return Undecided;
        yield return RequiredApprovals;
        yield return ApproverScope;
    }
}
