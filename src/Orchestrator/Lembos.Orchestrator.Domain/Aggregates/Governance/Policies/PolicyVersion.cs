using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>One immutable version of a policy's rules and enforcement mode.</summary>
/// <remarks>
/// A <c>PolicyEvaluation</c> names the version, so editing a policy cannot rewrite the history of the deployments it
/// already judged (ADR004).
/// </remarks>
public class PolicyVersion : VersionEntity
{
    public PolicyEnforcement Enforcement { get; private set; }
    public PolicyEvaluationPhase EvaluationPhase { get; private set; }

    private readonly List<PolicyRule> _rules = [];
    public IReadOnlyList<PolicyRule> Rules => _rules.AsReadOnly();

    private readonly List<PolicyRule> _conditions = [];

    /// <summary>Which intents this version applies to, as distinct from what it requires of them.</summary>
    public IReadOnlyList<PolicyRule> Conditions => _conditions.AsReadOnly();

    /// <summary>
    /// How many distinct people must agree to an intent this version covers, and from which groups. Null asks for
    /// nobody, but a warn-mode violation still asks for one person.
    /// </summary>
    public PolicyApprovalRequirement? ApprovalRequirement { get; private set; }

    /// <summary>
    /// How a destination this version covers takes releases that arrive while another is deploying there. Null keeps
    /// the default: the newest wins (ADR015).
    /// </summary>
    public ReleaseQueueDiscipline? ReleaseQueue { get; private set; }

    /// <summary>
    /// An external evaluator (OPA bundle, CEL expression reference) for conditions the <see cref="PolicyRule"/>
    /// vocabulary cannot express. It lets <see cref="PolicyFact"/> stay a closed set.
    /// </summary>
    public string? ExternalEvaluatorRef { get; private set; }

    // EF Core
    protected PolicyVersion() { }

    public PolicyVersion(
        Guid policyId,
        string versionTag,
        PolicyEnforcement enforcement,
        PolicyEvaluationPhase evaluationPhase,
        IEnumerable<PolicyRule>? rules,
        string? externalEvaluatorRef,
        string? description,
        Guid? createdById,
        IEnumerable<PolicyRule>? conditions = null,
        PolicyApprovalRequirement? approvalRequirement = null,
        ReleaseQueueDiscipline? releaseQueue = null)
        : base(policyId, versionTag, contentHash: null, description, createdById)
    {
        if (!Enum.IsDefined(enforcement))
            throw new OrchestratorDomainException($"Invalid policy enforcement '{enforcement}'.");
        if (!Enum.IsDefined(evaluationPhase))
            throw new OrchestratorDomainException($"Invalid policy evaluation phase '{evaluationPhase}'.");

        Enforcement = enforcement;
        EvaluationPhase = evaluationPhase;
        ExternalEvaluatorRef = string.IsNullOrWhiteSpace(externalEvaluatorRef) ? null : externalEvaluatorRef;

        if (rules is not null)
            _rules.AddRange(rules.Distinct());

        if (conditions is not null)
            _conditions.AddRange(conditions.Distinct());

        ApprovalRequirement = approvalRequirement;

        if (releaseQueue is { } discipline && !Enum.IsDefined(discipline))
            throw new OrchestratorDomainException($"Invalid release queue discipline '{discipline}'.");

        ReleaseQueue = releaseQueue;

        SetContentHash(BuildContentHash());
    }

    /// <summary>
    /// An empty draft. It enforces before deploying until its author changes that. Publishing refuses it until it asks
    /// for something (<see cref="AsksForAnything"/>).
    /// </summary>
    internal PolicyVersion(Guid policyId, string versionTag, string? description, Guid? createdById)
        : base(policyId, versionTag, contentHash: null, description, createdById)
    {
        Enforcement = PolicyEnforcement.Enforce;
        EvaluationPhase = PolicyEvaluationPhase.BeforeDeploy;
        SetContentHash(BuildContentHash());
    }

    /// <summary>
    /// False for a version with no rules, evaluator, approval or queue. Published, it would look configured and always
    /// pass, so publishing refuses it. A draft may be empty while it is written.
    /// </summary>
    public bool AsksForAnything =>
        _rules.Count > 0 || ExternalEvaluatorRef is not null || ApprovalRequirement is not null || ReleaseQueue is not null;

    // ── Content (draft only) ──
    //
    // Each is routed through the policy, which raises the amendment, and refuses only what it owns; what spans
    // sections — asking for anything, a queue on a version not asked on release — is the readiness's.

    /// <summary>Takes another version's content as this draft's starting point — never its tag or notes.</summary>
    internal void CopyContentFrom(PolicyVersion seed)
    {
        EnsureContentMutable();

        Enforcement = seed.Enforcement;
        EvaluationPhase = seed.EvaluationPhase;
        ExternalEvaluatorRef = seed.ExternalEvaluatorRef;
        _rules.Clear();
        _rules.AddRange(seed._rules);
        _conditions.Clear();
        _conditions.AddRange(seed._conditions);
        // Its own instance: the requirement is stored as the version's own columns, and two versions holding one
        // would be two owners of it.
        ApprovalRequirement = seed.ApprovalRequirement is { } approval
            ? new PolicyApprovalRequirement(approval.Approvers, approval.Scope)
            : null;
        ReleaseQueue = seed.ReleaseQueue;
        SetContentHash(BuildContentHash());
    }

    internal void SetEnforcement(PolicyEnforcement enforcement, PolicyEvaluationPhase evaluationPhase)
    {
        EnsureContentMutable();

        if (!Enum.IsDefined(enforcement))
            throw new OrchestratorDomainException($"Invalid policy enforcement '{enforcement}'.");
        if (!Enum.IsDefined(evaluationPhase))
            throw new OrchestratorDomainException($"Invalid policy evaluation phase '{evaluationPhase}'.");

        Enforcement = enforcement;
        EvaluationPhase = evaluationPhase;
        SetContentHash(BuildContentHash());
    }

    internal void ReplaceConditions(IEnumerable<PolicyRule>? conditions)
    {
        EnsureContentMutable();

        _conditions.Clear();
        _conditions.AddRange(conditions?.Distinct() ?? []);
        SetContentHash(BuildContentHash());
    }

    public void ReplaceRules(IEnumerable<PolicyRule>? rules)
    {
        EnsureContentMutable();

        _rules.Clear();
        _rules.AddRange(rules?.Distinct() ?? []);
        SetContentHash(BuildContentHash());
    }

    internal void SetApprovalRequirement(PolicyApprovalRequirement? requirement)
    {
        EnsureContentMutable();

        ApprovalRequirement = requirement;
        SetContentHash(BuildContentHash());
    }

    internal void SetReleaseQueue(ReleaseQueueDiscipline? discipline)
    {
        EnsureContentMutable();

        if (discipline is { } value && !Enum.IsDefined(value))
            throw new OrchestratorDomainException($"Invalid release queue discipline '{value}'.");

        ReleaseQueue = discipline;
        SetContentHash(BuildContentHash());
    }

    /// <summary>Whether this version applies to an intent with these facts.</summary>
    /// <returns>
    /// True when every condition holds or there are none, false when one does not, and null when one could not be
    /// decided. <paramref name="undecided"/> then says which.
    /// </returns>
    public bool? Selects(PolicyFacts facts, out IReadOnlyList<string> undecided) =>
        Selects(facts, NoFactsLater, out undecided, out _);

    /// <summary>
    /// Whether this version applies to an intent with these facts. A condition on a fact in <paramref name="later"/>
    /// that is not supplied yet is decided once the fact is supplied.
    /// </summary>
    /// <param name="deferred">
    /// The conditions left to the facts supplied later. The version applies only if they hold.
    /// </param>
    public bool? Selects(
        PolicyFacts facts, IReadOnlySet<string> later, out IReadOnlyList<string> undecided, out IReadOnlyList<PolicyRule> deferred)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(later);

        var unknown = new List<string>();
        var waiting = new List<PolicyRule>();
        deferred = waiting;

        foreach (var condition in _conditions)
        {
            if (IsLater(condition, facts, later))
            {
                waiting.Add(condition);
                continue;
            }

            switch (condition.Evaluate(facts))
            {
                case PolicyRuleOutcome.Violated:
                    undecided = [];
                    return false;
                case PolicyRuleOutcome.Indeterminate:
                    unknown.Add(
                        $"'{condition.Fact.Field}' was not supplied, so whether this applies (\"{condition}\") "
                        + "could not be decided.");
                    break;
            }
        }

        undecided = unknown;
        return unknown.Count == 0 ? true : null;
    }

    /// <summary>Who must agree to an intent with this outcome.</summary>
    /// <remarks>
    /// A warn-mode violation asks for at least one approver. Warn exists so a rule can be observed before it blocks,
    /// and a person who agrees to the finding is how it is observed. An audit-mode violation only records the finding,
    /// so it asks for no more than an allowed intent would. A blocked intent asks for nothing, because no number of
    /// approvals unblocks it.
    /// </remarks>
    public PolicyApprovalRequirement? ApprovalFor(PolicyDecisionOutcome outcome) => outcome switch
    {
        PolicyDecisionOutcome.Allowed => ApprovalRequirement,
        PolicyDecisionOutcome.Warned when Enforcement == PolicyEnforcement.Audit => ApprovalRequirement,
        PolicyDecisionOutcome.Warned => ApprovalRequirement ?? new PolicyApprovalRequirement(1),
        _ => null
    };

    /// <summary>
    /// Evaluates every rule and reduces the outcomes to one verdict. One rule that could not be decided makes the
    /// whole version <see cref="PolicyDecisionOutcome.Undecided"/>, because a policy is a conjunction.
    /// </summary>
    public PolicyDecisionOutcome EvaluateRules(PolicyFacts facts, out IReadOnlyList<string> findings) =>
        EvaluateRules(facts, NoFactsLater, out findings, out _);

    /// <summary>
    /// Evaluates every rule except those on a fact in <paramref name="later"/> that is not supplied yet, and reduces
    /// the outcomes to one verdict as <see cref="EvaluateRules(PolicyFacts, out IReadOnlyList{string})"/> does.
    /// </summary>
    /// <param name="deferred">The rules left out. They are checked once their fact is supplied.</param>
    public PolicyDecisionOutcome EvaluateRules(
        PolicyFacts facts, IReadOnlySet<string> later, out IReadOnlyList<string> findings, out IReadOnlyList<PolicyRule> deferred)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(later);

        var waiting = new List<PolicyRule>();
        deferred = waiting;

        if (ExternalEvaluatorRef is not null)
        {
            findings = [$"Delegates to external evaluator '{ExternalEvaluatorRef}', which was not consulted."];
            return PolicyDecisionOutcome.Undecided;
        }

        // Nothing to check but who agrees: allowed, and the approval requirement says what is owed.
        if (_rules.Count == 0)
        {
            findings = [];
            return PolicyDecisionOutcome.Allowed;
        }

        var violations = new List<string>();
        var unevaluated = new List<string>();

        foreach (var rule in _rules)
        {
            if (IsLater(rule, facts, later))
            {
                waiting.Add(rule);
                continue;
            }

            switch (rule.Evaluate(facts))
            {
                case PolicyRuleOutcome.Violated:
                    violations.Add(rule.Explain());
                    break;
                case PolicyRuleOutcome.Indeterminate:
                    unevaluated.Add($"'{rule.Fact.Field}' was not supplied, so \"{rule}\" could not be checked.");
                    break;
            }
        }

        if (unevaluated.Count > 0)
        {
            findings = [.. unevaluated, .. violations];
            return PolicyDecisionOutcome.Undecided;
        }

        if (violations.Count == 0)
        {
            findings = [];
            return PolicyDecisionOutcome.Allowed;
        }

        findings = violations;
        return Enforcement == PolicyEnforcement.Enforce
            ? PolicyDecisionOutcome.Denied
            : PolicyDecisionOutcome.Warned;
    }

    /// <summary>No fact is supplied later: every rule and condition is decided on the facts given.</summary>
    public static readonly IReadOnlySet<string> NoFactsLater = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="rule"/> waits for a fact supplied later. Asked before the rule is evaluated, because a
    /// presence rule reads a missing fact as absent, and a fact still to come is not absent.
    /// </summary>
    private static bool IsLater(PolicyRule rule, PolicyFacts facts, IReadOnlySet<string> later) =>
        later.Contains(rule.Fact.Field) && !facts.Contains(rule.Fact);

    /// <summary>Renders the rule set for an audit payload or a diff.</summary>
    public IReadOnlyList<string> DescribeRules() =>
        [.. _rules.Select(rule => rule.ToString())];

    /// <summary>Renders the conditions, for the same readers as <see cref="DescribeRules"/>.</summary>
    public IReadOnlyList<string> DescribeConditions() =>
        [.. _conditions.Select(condition => condition.ToString())];

    /// <summary>
    /// Everything this version decides on, in one line: when it applies, what it requires, who must agree and how
    /// releases queue. An evaluation records it as its summary.
    /// </summary>
    public string Summarize()
    {
        var parts = new List<string>();

        if (_conditions.Count > 0)
            parts.Add($"when {string.Join(" and ", DescribeConditions())}");
        if (_rules.Count > 0)
            parts.Add(string.Join("; ", DescribeRules()));
        if (ApprovalRequirement is { } approval)
            parts.Add($"needs {approval}");
        if (ReleaseQueue is { } queue)
            parts.Add($"releases queue {queue}");

        return string.Join(" · ", parts);
    }

    private string BuildContentHash()
    {
        var payload = string.Join(
            '|',
            [
                Enforcement.ToString(), EvaluationPhase.ToString(), ExternalEvaluatorRef ?? "-", .. DescribeRules(),
                "when", .. DescribeConditions(), "approval", ApprovalRequirement?.ToString() ?? "-",
                "queue", ReleaseQueue?.ToString() ?? "-"
            ]);

        return $"sha256:{Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(payload)))}";
    }
}
