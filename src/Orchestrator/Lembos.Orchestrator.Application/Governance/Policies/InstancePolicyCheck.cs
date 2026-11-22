using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Exceptions;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Application.Governance.Policies;

/// <summary>
/// Evaluates policy for work at an instance — a person's request, or an instance step group's policy step — and records
/// what it is held or blocked by (ADR006).
/// </summary>
/// <remarks>
/// <para>
/// <b>Whatever the work builds.</b> This covers a component's rollout, a resource, a foundation or slot level and a
/// teardown, however the work was asked for. The facts are gathered from the work itself (<see cref="InstanceFacts"/>),
/// so every step that asks gets its answer from the same facts.
/// </para>
/// <para>
/// <b>Evaluated here, never accepted from the caller.</b> The caller that records a plan is the execution plane. If
/// work recorded whatever verdicts it was handed, whoever planned the work would govern it.
/// </para>
/// </remarks>
public sealed class InstancePolicyCheck(
    IPolicyEvaluator evaluator,
    IPolicyRepository policies,
    IEnvironmentRepository environments,
    IComponentRepository components,
    IArtifactRepository artifacts)
{
    /// <summary>
    /// The verdicts an instance step group's policy step records at its <paramref name="checkpoint"/>. Each verdict
    /// names the policy version that gave it.
    /// </summary>
    internal async ValueTask<List<PolicyEvaluation>> EvaluateAtAsync(
        InstanceFacts work,
        PolicyEvaluationPhase checkpoint,
        CancellationToken ct) =>
        await RecordAsync(await DecideAsync(work, [checkpoint], ct), ct);

    /// <summary>
    /// The verdicts of <paramref name="verdict"/> as a step records them, each naming the policy version that gave it.
    /// </summary>
    internal ValueTask<List<PolicyEvaluation>> RecordedAsync(PolicyVerdict verdict, CancellationToken ct) =>
        RecordAsync(verdict, ct);

    private async ValueTask<List<PolicyEvaluation>> RecordAsync(PolicyVerdict verdict, CancellationToken ct)
    {

        var evaluations = new List<PolicyEvaluation>(verdict.Decisions.Count);
        foreach (var decision in verdict.Decisions)
        {
            // The decision names the version it ran, and the recorded phase, enforcement and rule summary
            // are read back off that version rather than copied, so the record cannot disagree with it.
            var policy = await policies.GetAsync(decision.PolicyId, ct)
                ?? throw new NotFoundException("Policy", decision.PolicyId);
            var version = policy.FindVersion(decision.PolicyVersionId)
                ?? throw new NotFoundException("PolicyVersion", decision.PolicyVersionId);

            var undecided = decision.Outcome == PolicyDecisionOutcome.Undecided;
            evaluations.Add(PolicyEvaluation.For(
                policy,
                version,
                ToOutcome(decision.Outcome),
                decision.Findings.Count == 0 ? null : string.Join(" ", decision.Findings),
                undecided,
                decision.Approval));
        }

        return evaluations;
    }

    /// <summary>
    /// What a policy's scope is matched against: the component or resource being worked on, or, for work that builds
    /// or tears down one of an environment's levels, the environment. A scope can name those. It has no way to name an
    /// environment instance or a slot.
    /// </summary>
    private static EntityRef TargetOf(InstanceFacts work) =>
        work.IsEnvironmentLevel ? work.EnvironmentRef : work.SubjectRef;

    private static PolicyOutcome ToOutcome(PolicyDecisionOutcome outcome) => outcome switch
    {
        PolicyDecisionOutcome.Allowed => PolicyOutcome.Pass,
        PolicyDecisionOutcome.Warned => PolicyOutcome.Warn,
        _ => PolicyOutcome.Fail
    };

    private async ValueTask<PolicyVerdict> DecideAsync(
        InstanceFacts work,
        IEnumerable<PolicyEvaluationPhase> phases,
        CancellationToken ct)
    {
        var facts = await GatherFactsAsync(work, ct);
        var decisions = new List<PolicyDecision>();

        foreach (var phase in phases)
            decisions.AddRange((await evaluator.EvaluateAsync(TargetOf(work), phase, facts, ct)).Decisions);

        return new PolicyVerdict(decisions);
    }

    /// <summary>
    /// Gathers the facts as completely as the work allows, from the work and not from anything the caller sends. A fact
    /// left out here makes every rule that addresses it undecided, and an undecided rule blocks.
    /// </summary>
    internal async ValueTask<PolicyFacts> GatherFactsAsync(InstanceFacts work, CancellationToken ct)
    {
        var facts = PolicyFacts.Create();

        facts.Add(PolicyFact.InstanceOperation, PolicyFact.ValueOf(work.Operation));
        facts.Add(PolicyFact.InstanceIsRollback, work.IsRollback);
        facts.Add(PolicyFact.InstanceType, PolicyFact.ValueOf(work.InstanceType));
        facts.Add(PolicyFact.InstanceTool, PolicyFact.ValueOf(work.Tool));

        if (await environments.GetAsync(work.EnvironmentRef.Id, ct) is { } environment)
        {
            facts.Add(PolicyFact.EnvironmentStage, environment.Stage.Value);
            facts.Add(PolicyFact.EnvironmentType, environment.Type.ToString());

            // The version the work pinned, not whichever is in force now: work planned against an older version
            // builds what that version declares.
            var version = work.EnvironmentVersionRef is { } pinned
                ? environment.FindVersion(pinned.Id)
                : environment.EffectiveVersion;

            if (version?.FindSlot(work.SlotName) is { } slot)
                facts.AddEach(PolicyFact.SlotDimension, slot.Dimensions.Select(dimension => dimension.ToString()));
        }

        if (work.InstanceType == InstanceType.Component
            && await components.GetAsync(work.SubjectRef.Id, ct) is { } component)
        {
            facts.Add(PolicyFact.ComponentLifecycle, component.Lifecycle.Value);
        }

        if (work.ArtifactRef is { } artifactRef
            && await artifacts.GetAsync(artifactRef.Id, ct) is { } artifact)
        {
            facts.Add(PolicyFact.ArtifactIsSigned, artifact.Provenance.IsSigned);
            facts.Add(PolicyFact.ArtifactHasSbom, artifact.Provenance.HasSbom);
            facts.Add(PolicyFact.ArtifactSourceRepository, artifact.Provenance.SourceRepository);
        }

        return facts.Build();
    }
}
