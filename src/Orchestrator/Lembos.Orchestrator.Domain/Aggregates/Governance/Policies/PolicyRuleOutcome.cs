namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// What evaluating one rule concluded. <see cref="Indeterminate"/> means the rule's fact was never supplied, so the
/// rule was not checked. The caller decides what that means.
/// </summary>
public enum PolicyRuleOutcome
{
    Satisfied = 1,
    Violated = 2,
    Indeterminate = 3
}
