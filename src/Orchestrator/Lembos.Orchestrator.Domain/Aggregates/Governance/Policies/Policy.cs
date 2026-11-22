using Lembos.Core.Governance;
using Lembos.Core.Versioning;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Domain.Versioning;

namespace Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;

/// <summary>
/// A governance guardrail: a scope saying what it governs, and versioned rules saying what it requires.
/// </summary>
/// <remarks>
/// Everything that decides an outcome (rules, enforcement mode, evaluation phase) lives on
/// <see cref="PolicyVersion"/>, so an evaluation recorded against a deployment can be replayed exactly as it ran.
/// </remarks>
public class Policy : PublishableEntity<Principal, Group, PolicyVersion>, IAggregateRoot, IHasQualifiedName, IArchivable
{
    public QualifiedName Name { get; private set; } = null!;
    public string? Description { get; private set; }
    public PolicyCategory Category { get; private set; }
    public PolicyStatus Status { get; private set; }

    /// <inheritdoc />
    public bool IsArchived => Status == PolicyStatus.Archived;

    /// <summary>
    /// Never null: an unrestricted scope is <see cref="PolicyScope.Everything"/>, a platform-wide guardrail.
    /// </summary>
    public PolicyScope Scope { get; private set; } = PolicyScope.Everything;

    // EF Core
    protected Policy() { }

    public Policy(
        QualifiedName name,
        Guid ownerId,
        PolicyCategory category,
        PolicyScope? scope,
        string? description,
        Guid? createdById)
        : base(ownerId, createdById)
    {
        if (name is null)
            throw new OrchestratorDomainException("Policy name is required.");
        if (!Enum.IsDefined(category))
            throw new OrchestratorDomainException($"Invalid policy category '{category}'.");

        Id = Guid.CreateVersion7();
        Name = name;
        Category = category;
        Scope = scope ?? PolicyScope.Everything;
        Description = description;
        Status = PolicyStatus.Active;

        RaiseDomainEvent(new PolicyCreatedDomainEvent(Id, name.ToString(), category.ToString()));
    }

    /// <summary>Creates a policy with a fixed id, for the built-in guardrails seeded at startup.</summary>
    public static Policy CreateSeeded(
        Guid id,
        QualifiedName name,
        Guid ownerId,
        PolicyCategory category,
        PolicyScope? scope,
        string? description,
        Guid? createdById)
    {
        var policy = new Policy(name, ownerId, category, scope, description, createdById)
        {
            Id = id
        };

        return policy;
    }

    /// <summary>
    /// The version an evaluation uses: the latest published one. Null when the policy is not active or has no published
    /// version yet. Then the policy decides nothing.
    /// </summary>
    public PolicyVersion? EffectiveVersion => Status == PolicyStatus.Active ? LatestPublished : null;

    public bool AppliesTo(EntityRef target, PolicyEvaluationPhase phase)
    {
        var version = EffectiveVersion;

        return version is not null
            && version.EvaluationPhase == phase
            && Scope.Covers(target);
    }

    /// <summary>
    /// Null when the policy does not apply: wrong phase, out of scope, not active, or no published version.
    /// </summary>
    public PolicyDecision? Evaluate(EntityRef target, PolicyEvaluationPhase phase, PolicyFacts facts) =>
        AsksOf(target, phase, facts, PolicyVersion.NoFactsLater)?.Decision;

    /// <summary>
    /// What this policy asks of an intent that is judged before every fact is known, or null when it does not apply.
    /// It holds the decision on the facts given, and the rules and conditions on a fact in <paramref name="later"/>,
    /// which are decided once that fact is supplied (ADR006). With nothing later, the decision is
    /// <see cref="Evaluate"/>'s.
    /// </summary>
    public PolicyAsks? AsksOf(EntityRef target, PolicyEvaluationPhase phase, PolicyFacts facts, IReadOnlySet<string> later)
    {
        if (Status != PolicyStatus.Active || !AppliesTo(target, phase))
            return null;

        var version = EffectiveVersion;
        if (version is null)
            return null;

        // Its conditions decide whether it has anything to say. One that does not hold is the same as being out
        // of scope; one nobody could decide is undecided, which blocks — not knowing whether a guardrail applies
        // is not knowing that it passed.
        switch (version.Selects(facts, later, out var unknown, out var conditions))
        {
            case false:
                return null;
            case null:
                return new PolicyAsks(
                    new PolicyDecision(
                        Id, version.Id, Name.ToString(), version.VersionTag, version.Enforcement,
                        PolicyDecisionOutcome.Undecided, unknown),
                    [], [], null);
        }

        var outcome = version.EvaluateRules(facts, later, out var findings, out var checks);
        var decision = new PolicyDecision(
            Id, version.Id, Name.ToString(), version.VersionTag, version.Enforcement, outcome, findings,
            version.ApprovalFor(outcome), version.ReleaseQueue, Scope.Specificity);
        var failed = version.Enforcement == PolicyEnforcement.Enforce
            ? PolicyDecisionOutcome.Denied
            : PolicyDecisionOutcome.Warned;

        return new PolicyAsks(decision, conditions, checks, checks.Count == 0 ? null : version.ApprovalFor(failed));
    }

    // ── Versions ──

    public PolicyVersion PublishNewVersion(
        string versionTag,
        PolicyEnforcement enforcement,
        PolicyEvaluationPhase evaluationPhase,
        IEnumerable<PolicyRule>? rules,
        string? externalEvaluatorRef,
        string? description,
        Guid? publishedByUserId,
        IEnumerable<PolicyRule>? conditions = null,
        PolicyApprovalRequirement? approvalRequirement = null,
        ReleaseQueueDiscipline? releaseQueue = null)
    {
        var version = new PolicyVersion(
            Id, versionTag, enforcement, evaluationPhase, rules,
            externalEvaluatorRef, description, publishedByUserId, conditions, approvalRequirement, releaseQueue);

        return AddVersion(version, publishImmediately: true, actingUserId: publishedByUserId);
    }

    public PolicyVersion DraftNewVersion(
        string versionTag,
        PolicyEnforcement enforcement,
        PolicyEvaluationPhase evaluationPhase,
        IEnumerable<PolicyRule>? rules,
        string? externalEvaluatorRef,
        string? description,
        Guid? createdByUserId,
        IEnumerable<PolicyRule>? conditions = null,
        PolicyApprovalRequirement? approvalRequirement = null,
        ReleaseQueueDiscipline? releaseQueue = null)
    {
        var version = new PolicyVersion(
            Id, versionTag, enforcement, evaluationPhase, rules,
            externalEvaluatorRef, description, createdByUserId, conditions, approvalRequirement, releaseQueue);

        return AddVersion(version, publishImmediately: false, actingUserId: createdByUserId);
    }

    // ── A draft, section by section (ADR017) ──

    /// <summary>
    /// Starts a draft, empty or with everything <paramref name="copyFromVersionId"/> decides. The tag and notes are not
    /// copied: a duplicate tag is refused, so a copied tag would fail for a reason unrelated to the author's change.
    /// </summary>
    public PolicyVersion DraftNewVersion(
        string versionTag,
        Guid? copyFromVersionId,
        string? description,
        Guid? createdByUserId)
    {
        var seed = copyFromVersionId is { } seedId
            ? FindVersion(seedId) ?? throw new OrchestratorDomainException(
                $"Version '{seedId}' is not a version of policy '{Name}'.")
            : null;

        var version = new PolicyVersion(
            Id, versionTag?.Trim() ?? string.Empty, string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            createdByUserId);

        if (seed is not null)
            version.CopyContentFrom(seed);

        return AddVersion(version, publishImmediately: false, actingUserId: createdByUserId);
    }

    public PolicyVersion SetDraftEnforcement(
        Guid versionId,
        PolicyEnforcement enforcement,
        PolicyEvaluationPhase evaluationPhase,
        Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.SetEnforcement(enforcement, evaluationPhase));

    /// <summary>With no conditions, the version applies to everything in its scope.</summary>
    public PolicyVersion SetDraftConditions(Guid versionId, IEnumerable<PolicyRule>? conditions, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.ReplaceConditions(conditions));

    public PolicyVersion SetDraftRules(Guid versionId, IEnumerable<PolicyRule>? rules, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.ReplaceRules(rules));

    /// <summary>A null requirement asks nobody to agree.</summary>
    public PolicyVersion SetDraftApproval(
        Guid versionId,
        PolicyApprovalRequirement? requirement,
        Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.SetApprovalRequirement(requirement));

    /// <summary>Null sets no order, so the newest release wins (ADR015).</summary>
    public PolicyVersion SetDraftReleaseQueue(
        Guid versionId,
        ReleaseQueueDiscipline? discipline,
        Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version => version.SetReleaseQueue(discipline));

    public PolicyVersion SetDraftNotes(Guid versionId, string? description, Guid? modifiedByUserId) =>
        Amend(versionId, modifiedByUserId, version =>
            version.UpdateDescription(string.IsNullOrWhiteSpace(description) ? null : description.Trim()));

    /// <summary>
    /// Corrects a draft's tag. Only a draft's tag changes, because an evaluation names a published tag. The draft
    /// exists from its first sheet, so a mistyped tag must not mean discarding it.
    /// </summary>
    public PolicyVersion RenameDraftVersion(Guid versionId, string versionTag, Guid? modifiedByUserId)
    {
        var version = RenameDraft(versionId, versionTag, modifiedByUserId);
        Amended(version);
        return version;
    }

    /// <summary>Removes a draft version outright, freeing its tag. Nothing refers to a draft.</summary>
    public void DiscardDraftVersion(Guid versionId, Guid? modifiedByUserId)
    {
        var version = FindVersion(versionId)
            ?? throw new OrchestratorDomainException($"Version '{versionId}' not found on policy '{Name}'.");

        var tag = version.VersionTag;

        RemoveDraft(versionId, modifiedByUserId);

        RaiseDomainEvent(new PolicyVersionDiscardedDomainEvent(Id, versionId, tag));
    }

    /// <summary>
    /// Changes one section of a draft. Refused unless the version is a draft and the policy is not archived.
    /// </summary>
    private PolicyVersion Amend(Guid versionId, Guid? modifiedByUserId, Action<PolicyVersion> change)
    {
        EnsureAcceptingNewVersions();

        var version = FindVersion(versionId)
            ?? throw new OrchestratorDomainException($"Version '{versionId}' not found on policy '{Name}'.");

        // An edit that changes nothing a reader can tell apart is no amendment.
        var before = (version.ContentHash, version.Description);

        change(version);

        if (before == (version.ContentHash, version.Description))
            return version;

        Touch(modifiedByUserId);
        Amended(version);
        return version;
    }

    private void Amended(PolicyVersion version) =>
        RaiseDomainEvent(new PolicyVersionAmendedDomainEvent(Id, version.Id, version.VersionTag, version.ContentHash));

    // ── Readiness ──

    /// <summary>
    /// The status of each section of a draft. Publishing refuses on it, and the version page shows it before anyone
    /// presses Publish (ADR017). Each section checks its own rules when it is written, so what this blocks spans
    /// sections.
    /// </summary>
    public DraftReadiness ReadinessOf(PolicyVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);

        var promotion = version.EvaluationPhase == PolicyEvaluationPhase.PromotionTime;

        List<ReadinessItem> items =
        [
            new(PolicySections.Enforcement, ReadinessState.Ready,
                $"{version.Enforcement}, asked {Phrase(version.EvaluationPhase)}."),
            new(PolicySections.Conditions, ReadinessState.Ready, version.Conditions.Count switch
            {
                0 => "Everything in its scope.",
                1 => "1 condition.",
                var count => $"{count} conditions."
            }),
            new(PolicySections.Rules, ReadinessState.Ready, version.Rules.Count switch
            {
                0 => "No rules.",
                1 => "1 rule.",
                var count => $"{count} rules."
            }),
            new(PolicySections.Approval, ReadinessState.Ready,
                version.ApprovalRequirement is { } approval ? $"Needs {approval}." : "Nobody has to agree.")
        ];

        if (promotion || version.ReleaseQueue is not null)
        {
            items.Add(new ReadinessItem(PolicySections.ReleaseQueue, ReadinessState.Ready,
                version.ReleaseQueue switch
                {
                    ReleaseQueueDiscipline.InOrder => "In the order they arrive.",
                    ReleaseQueueDiscipline.Alongside => "Alongside one another.",
                    ReleaseQueueDiscipline.NewestWins => "The newest wins.",
                    _ => "Says nothing; the newest wins."
                }));
        }

        if (!version.AsksForAnything)
        {
            items.Add(new ReadinessItem(PolicySections.Rules, ReadinessState.Blocked,
                "It asks for nothing — no rule, approval or release queue — and would pass everything it covers."));
        }

        if (version.ReleaseQueue is not null && !promotion)
        {
            items.Add(new ReadinessItem(PolicySections.ReleaseQueue, ReadinessState.Blocked,
                "Only a promotion-time version says how releases queue — nothing else is asked about it."));
        }

        // What the phase always supplies decides some rows before anything is asked: a condition it never meets means
        // the version applies to nothing there, and a rule it never meets fails everything.
        var fixedFacts = PolicyPhaseFacts.FixedAt(version.EvaluationPhase);

        if (fixedFacts.Count > 0)
        {
            var known = PolicyFacts.Create();
            foreach (var (fact, value) in fixedFacts)
                known.Add(fact, value);
            var atPhase = known.Build();

            // Only a rule on a fact the phase fixes: a presence rule reads any other fact as absent, which here means only
            // that it is not fixed, not that it never holds.
            bool NeverHolds(PolicyRule rule) =>
                fixedFacts.Any(known => known.Fact == rule.Fact) && rule.Evaluate(atPhase) == PolicyRuleOutcome.Violated;

            foreach (var condition in version.Conditions.Where(NeverHolds))
            {
                items.Add(new ReadinessItem(PolicySections.Conditions, ReadinessState.Blocked,
                    $"\"{condition}\" never holds {Phrase(version.EvaluationPhase)}, where {Fixed(fixedFacts, condition.Fact)} — "
                    + "the version would apply to nothing."));
            }

            foreach (var rule in version.Rules.Where(NeverHolds))
            {
                items.Add(new ReadinessItem(PolicySections.Rules, ReadinessState.Blocked,
                    $"\"{rule}\" never holds {Phrase(version.EvaluationPhase)}, where {Fixed(fixedFacts, rule.Fact)} — "
                    + "it would fail everything it covers."));
            }
        }

        if (version.ExternalEvaluatorRef is { } evaluator)
        {
            items.Add(new ReadinessItem(PolicySections.Rules, ReadinessState.Caution,
                $"It delegates to '{evaluator}', which is never consulted, so it decides nothing it covers."));
        }

        return new DraftReadiness(items);
    }

    /// <summary>How a refusal names a version.</summary>
    public string Describe(PolicyVersion version) => $"Version '{version.VersionTag}' of policy '{Name}'";

    private static string Fixed(IReadOnlyList<(PolicyFact Fact, string Value)> facts, PolicyFact fact) =>
        $"{fact.Field} is always {facts.First(known => known.Fact == fact).Value}";

    private static string Phrase(PolicyEvaluationPhase phase) => phase switch
    {
        PolicyEvaluationPhase.PlanTime => "at plan time",
        PolicyEvaluationPhase.PreDeploy => "before deploying",
        PolicyEvaluationPhase.PromotionTime => "at promotion",
        PolicyEvaluationPhase.DecommissionTime => "at decommission",
        _ => phase.ToString()
    };

    // ── Mutations ──

    public void Rename(QualifiedName newName, Guid? modifiedByUserId)
    {
        if (newName is null)
            throw new OrchestratorDomainException("Policy name is required.");
        if (Name == newName)
            return;

        var oldName = Name;
        Name = newName;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new PolicyRenamedDomainEvent(Id, oldName.ToString(), newName.ToString()));
    }

    public void UpdateDescription(string? description, Guid? modifiedByUserId)
    {
        if (Description == description)
            return;

        Description = description;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PolicyDescriptionChangedDomainEvent(Id, Name.ToString()));
    }

    public void ChangeCategory(PolicyCategory category, Guid? modifiedByUserId)
    {
        if (!Enum.IsDefined(category))
            throw new OrchestratorDomainException($"Invalid policy category '{category}'.");
        if (Category == category)
            return;

        var oldCategory = Category;
        Category = category;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new PolicyCategoryChangedDomainEvent(
            Id, oldCategory.ToString(), category.ToString()));
    }

    public void UpdateScope(PolicyScope? scope, Guid? modifiedByUserId)
    {
        var next = scope ?? PolicyScope.Everything;

        if (Scope == next)
            return;

        Scope = next;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new PolicyScopeChangedDomainEvent(Id));
    }

    /// <summary>Stops evaluating this policy without retiring it.</summary>
    public void Suspend(string reason, Guid? modifiedByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("A reason is required to suspend a policy.");
        if (Status == PolicyStatus.Archived)
            throw new OrchestratorDomainException($"Policy '{Name}' is archived and cannot be suspended.");
        if (Status == PolicyStatus.Suspended)
            throw new OrchestratorDomainException($"Policy '{Name}' is already suspended.");

        Status = PolicyStatus.Suspended;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PolicySuspendedDomainEvent(Id, Name.ToString(), reason));
    }

    public void Resume(Guid? modifiedByUserId)
    {
        if (Status != PolicyStatus.Suspended)
            throw new OrchestratorDomainException($"Policy '{Name}' is not suspended.");

        Status = PolicyStatus.Active;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PolicyResumedDomainEvent(Id, Name.ToString()));
    }

    public void Archive(string reason, Guid? modifiedByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("A reason is required to archive a policy.");
        if (Status == PolicyStatus.Archived)
            throw new OrchestratorDomainException($"Policy '{Name}' is already archived.");

        Status = PolicyStatus.Archived;

        // No version of a retired policy should still look like a live guardrail.
        DeprecateAllPublishedVersions($"Policy archived: {reason}");

        Touch(modifiedByUserId);
        RaiseDomainEvent(new PolicyArchivedDomainEvent(Id, Name.ToString(), reason));
    }

    public void Restore(Guid? modifiedByUserId)
    {
        if (Status != PolicyStatus.Archived)
            throw new OrchestratorDomainException($"Policy '{Name}' is not archived.");

        Status = PolicyStatus.Active;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PolicyRestoredDomainEvent(Id, Name.ToString()));
    }

    // ── Versioning hooks ──

    protected override void OnVersionPublished(PolicyVersion version) =>
        RaiseDomainEvent(new PolicyVersionPublishedDomainEvent(
            Id, version.Id, version.VersionTag,
            version.Enforcement.ToString(),
            version.EvaluationPhase.ToString(),
            version.DescribeRules()));

    protected override void OnVersionStatusChanged(
        PolicyVersion version,
        VersionStatus previousStatus) =>
        RaiseDomainEvent(new PolicyVersionStatusChangedDomainEvent(
            Id, version.Id, version.VersionTag,
            previousStatus.ToString(), version.Status.ToString(), version.StatusReason));

    protected override void EnsureVersionPublishable(PolicyVersion version) =>
        ReadinessOf(version).EnsurePublishable(Describe(version));

    protected override void EnsureAcceptingNewVersions()
    {
        if (Status == PolicyStatus.Archived)
            throw new OrchestratorDomainException(
                $"Policy '{Name}' is archived and cannot accept new versions.");
    }

    protected override string DescribeSelf() => Name.ToString();
}
