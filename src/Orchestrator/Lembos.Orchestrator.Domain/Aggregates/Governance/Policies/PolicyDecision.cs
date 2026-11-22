using Lembos.Core.Governance;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>What a policy version concluded about one intent, and what to do about it.</summary>
public enum PolicyDecisionOutcome
{
    /// <summary>Every rule was satisfied.</summary>
    Allowed = 1,

    /// <summary>
    /// At least one rule was violated, but the version only warns or audits. The intent proceeds and the finding is
    /// recorded.
    /// </summary>
    Warned = 2,

    /// <summary>At least one rule was violated, and the version enforces.</summary>
    Denied = 3,

    /// <summary>
    /// The version could not be decided: a rule's fact was not supplied, or it delegates to an external evaluator that
    /// was not consulted. Never treated as allowed.
    /// </summary>
    Undecided = 4
}

/// <summary>
/// One policy version's verdict, carrying the version id so an audit can reconstruct exactly what was
/// enforced even after the policy has been edited.
/// </summary>
/// <param name="Approval">
/// Who has to agree before the intent goes ahead, as <see cref="PolicyVersion.ApprovalFor"/> gives it. Null where
/// nobody does.
/// </param>
/// <param name="ReleaseQueue">How releases queue at a destination. Null where the version says nothing.</param>
/// <param name="ScopeSpecificity">
/// How narrowly the policy is scoped (<see cref="PolicyScope.Specificity"/>), so the narrowest of several settings
/// wins.
/// </param>
public sealed record PolicyDecision(
    Guid PolicyId,
    Guid PolicyVersionId,
    string PolicyName,
    string VersionTag,
    PolicyEnforcement Enforcement,
    PolicyDecisionOutcome Outcome,
    IReadOnlyList<string> Findings,
    PolicyApprovalRequirement? Approval = null,
    ReleaseQueueDiscipline? ReleaseQueue = null,
    int ScopeSpecificity = 0)
{
    /// <summary>Whether this decision alone stops the intent.</summary>
    public bool Blocks => Outcome is PolicyDecisionOutcome.Denied or PolicyDecisionOutcome.Undecided;

    public override string ToString() =>
        Findings.Count == 0
            ? $"{PolicyName}@{VersionTag}: {Outcome}"
            : $"{PolicyName}@{VersionTag}: {Outcome} — {string.Join("; ", Findings)}";
}

/// <summary>
/// What one policy asks of an intent judged before every fact is known (ADR006), such as a release path read before a
/// release carries the build its rules may read.
/// </summary>
/// <param name="Decision">The decision on the facts given. Rules left to later facts do not count in it.</param>
/// <param name="Conditions">
/// The conditions on later facts that the policy applies under. Empty where it applies whatever they are.
/// </param>
/// <param name="Checks">The rules on later facts, checked once they are supplied.</param>
/// <param name="IfCheckFails">
/// Who has to agree when one of <paramref name="Checks"/> fails, as the version answers a violation. Null where a
/// failing check refuses the intent, and where there are no checks.
/// </param>
public sealed record PolicyAsks(
    PolicyDecision Decision,
    IReadOnlyList<PolicyRule> Conditions,
    IReadOnlyList<PolicyRule> Checks,
    PolicyApprovalRequirement? IfCheckFails);
