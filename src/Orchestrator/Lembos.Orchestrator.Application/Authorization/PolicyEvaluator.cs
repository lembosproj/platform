using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.SeedWork;
using Microsoft.Extensions.Logging;

namespace Lembos.Orchestrator.Application.Authorization;

/// <summary>The verdict across every policy that applied to one intent.</summary>
public sealed record PolicyVerdict(IReadOnlyList<PolicyDecision> Decisions)
{
    public static readonly PolicyVerdict NotGoverned = new([]);

    /// <summary>Decisions that stop the intent: a denial, or a guardrail that could not be evaluated.</summary>
    public IReadOnlyList<PolicyDecision> Blocking => [.. Decisions.Where(decision => decision.Blocks)];

    /// <summary>Violations recorded without stopping the intent — warn and audit mode findings.</summary>
    public IReadOnlyList<PolicyDecision> Warnings =>
        [.. Decisions.Where(decision => decision.Outcome == PolicyDecisionOutcome.Warned)];

    public bool IsAllowed => Blocking.Count == 0;

    /// <summary>
    /// How releases queue at the destination that these decisions were about: the narrowest setting, or the default.
    /// </summary>
    public ReleaseQueueDiscipline ReleaseQueue =>
        ReleaseQueueResolver.DisciplineOf(Decisions
            .Where(decision => decision.ReleaseQueue is not null)
            .Select(decision => (decision.ReleaseQueue!.Value, decision.ScopeSpecificity)));
}

/// <summary>
/// The third authorization layer: is this specific intent allowed right now?
/// </summary>
/// <remarks>
/// It is separate from the first two layers because it asks a question that neither of them can ask. Permissions
/// answer whether a principal may do a class of thing. Ownership answers whether they reach a particular entity.
/// Neither can express "not during a change freeze" or "not with an unsigned artifact". That is a condition on facts,
/// and this layer evaluates it.
/// </remarks>
public interface IPolicyEvaluator
{
    Task<PolicyVerdict> EvaluateAsync(
        EntityRef target,
        PolicyEvaluationPhase phase,
        PolicyFacts facts,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// What each policy that applies asks of an intent that is judged before the facts in <paramref name="later"/>
    /// are supplied: its decision on <paramref name="facts"/>, and the rules and conditions that are left to the later
    /// facts.
    /// </summary>
    /// <remarks>
    /// Nothing is logged. Nothing is decided yet, so a warning here would be one that nobody acted on.
    /// </remarks>
    Task<IReadOnlyList<PolicyAsks>> AsksAsync(
        EntityRef target,
        PolicyEvaluationPhase phase,
        PolicyFacts facts,
        IReadOnlySet<string> later,
        CancellationToken cancellationToken = default);
}

public sealed class PolicyEvaluator(
    IPolicyReader policies,
    ILogger<PolicyEvaluator> logger) : IPolicyEvaluator
{
    public async Task<PolicyVerdict> EvaluateAsync(
        EntityRef target,
        PolicyEvaluationPhase phase,
        PolicyFacts facts,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(facts);

        var candidates = await policies.GetActiveForPhaseAsync(phase, cancellationToken);

        var decisions = new List<PolicyDecision>();
        foreach (var policy in candidates)
        {
            // Null means the policy does not apply — wrong scope, suspended, or no published version. It is
            // not recorded, because an audit trail should not claim a policy was consulted when it was not.
            if (policy.Evaluate(target, phase, facts) is { } decision)
                decisions.Add(decision);
        }

        var verdict = new PolicyVerdict(decisions);

        // Warnings are logged even though they do not block: warn mode exists to be observed, and a finding
        // nobody sees is the same as no guardrail.
        foreach (var warning in verdict.Warnings)
            logger.LogWarning("Policy {Policy} warned for {Target}: {Findings}", warning.PolicyName, target, warning.Findings);

        return verdict;
    }

    public async Task<IReadOnlyList<PolicyAsks>> AsksAsync(
        EntityRef target,
        PolicyEvaluationPhase phase,
        PolicyFacts facts,
        IReadOnlySet<string> later,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(later);

        var candidates = await policies.GetActiveForPhaseAsync(phase, cancellationToken);

        return [.. candidates.Select(policy => policy.AsksOf(target, phase, facts, later)).OfType<PolicyAsks>()];
    }
}

public static class PolicyVerdictExtensions
{
    /// <summary>
    /// Throws when the verdict blocks, with every finding in the message.
    /// </summary>
    /// <remarks>
    /// An undecided guardrail blocks just as a denied one does, and the message says which it was. "Could not be
    /// evaluated" and "was violated" need different fixes. Mixing them up would send someone to look for a rule breach
    /// that never happened.
    /// </remarks>
    public static void EnsureAllowed(this PolicyVerdict verdict)
    {
        if (verdict.IsAllowed)
            return;

        var reasons = verdict.Blocking.Select(decision =>
        {
            var verb = decision.Outcome == PolicyDecisionOutcome.Undecided ? "could not be evaluated" : "was violated";
            return $"'{decision.PolicyName}@{decision.VersionTag}' {verb}: {string.Join(" ", decision.Findings)}";
        });

        throw new ForbiddenException("Policy blocked this operation. " + string.Join(" | ", reasons));
    }
}
