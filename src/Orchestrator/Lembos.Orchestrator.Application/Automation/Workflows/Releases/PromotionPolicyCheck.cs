using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Authorization;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Catalog.Components;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Artifacts;
using Lembos.Orchestrator.Domain.SeedWork;
using DeliveryEnvironment = Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments.Environment;

namespace Lembos.Orchestrator.Application.Automation.Workflows.Releases;

/// <summary>
/// Evaluates <see cref="PolicyEvaluationPhase.PromotionTime"/> policies for a release entering a destination (ADR015).
/// </summary>
/// <remarks>
/// <b>Every destination, and the only thing that holds one.</b> A promotion-time policy is a platform team's guardrail,
/// and a guardrail that a path's author could avoid by leaving a condition off the path would not be one. So the path
/// carries no such condition, and this check asks who has to approve, for every destination alike.
/// <para>
/// The policies are judged from what is known before anything is placed: the environment, the subject, and the build
/// that a component's release carries. A blocking verdict fails the destination's step. A policy that asks for
/// approvers makes the destination wait for them. Their approvals are counted per permission, as a step's approvals
/// are.
/// </para>
/// </remarks>
public sealed class PromotionPolicyCheck(
    IPolicyEvaluator evaluator,
    IComponentReader components,
    IArtifactReader artifacts)
{
    public const PolicyEvaluationPhase Phase = PolicyEvaluationPhase.PromotionTime;

    /// <summary>
    /// The facts that a component's release brings with its build. A version's path is read before any release carries
    /// a build. So a rule that reads these facts is a check made on each build, not a rule that nobody can decide.
    /// </summary>
    internal static readonly IReadOnlySet<string> BuildFacts = new HashSet<string>(
        [PolicyFact.ArtifactIsSigned.Field, PolicyFact.ArtifactHasSbom.Field, PolicyFact.ArtifactSourceRepository.Field],
        StringComparer.Ordinal);

    internal async Task<PolicyVerdict> DecideAsync(ReleaseWorkflow release, DeliveryEnvironment environment, CancellationToken ct) =>
        await evaluator.EvaluateAsync(
            release.Subject, Phase, await GatherFactsAsync(release.Subject, release.ArtifactRef, environment, ct), ct);

    /// <summary>
    /// What a release of <paramref name="subject"/> going into <paramref name="environment"/> is asked for there, read
    /// before any release is made (ADR015). It uses the same facts that <see cref="DecideAsync"/> judges by, except the
    /// build's facts: a component's release brings them, and its path cannot know them. A resource's release brings no
    /// build, so a rule that reads one is undecided here, as it is at the gate.
    /// </summary>
    internal async Task<IReadOnlyList<PolicyAsks>> AsksBeforeReleaseAsync(
        EntityRef subject, DeliveryEnvironment environment, CancellationToken ct) =>
        await evaluator.AsksAsync(
            subject,
            Phase,
            await GatherFactsAsync(subject, artifactRef: null, environment, ct),
            subject.Type == CatalogEntityTypes.Component ? BuildFacts : PolicyVersion.NoFactsLater,
            ct);

    /// <summary>
    /// What is true of the release before it places anything. The facts that a group's own evaluation adds — its tool,
    /// its slot — are not known yet. A rule that reads them is undecided here, and an undecided rule blocks.
    /// </summary>
    private async Task<PolicyFacts> GatherFactsAsync(
        EntityRef subject,
        EntityRef? artifactRef,
        DeliveryEnvironment environment,
        CancellationToken ct)
    {
        var facts = PolicyFacts.Create();

        foreach (var (fact, value) in PolicyPhaseFacts.FixedAt(Phase))
            facts.Add(fact, value);

        facts.Add(PolicyFact.InstanceIsRollback, false);
        facts.Add(PolicyFact.InstanceType, subject.Type);
        facts.Add(PolicyFact.EnvironmentStage, environment.Stage.Value);
        facts.Add(PolicyFact.EnvironmentType, environment.Type.ToString());

        if (subject.Type == CatalogEntityTypes.Component
            && await components.GetAsync(subject.Id, ct) is { } component)
        {
            facts.Add(PolicyFact.ComponentLifecycle, component.Lifecycle.Value);
        }

        if (artifactRef is not null && await artifacts.GetAsync(artifactRef.Id, ct) is { } artifact)
        {
            facts.Add(PolicyFact.ArtifactIsSigned, artifact.Provenance.IsSigned);
            facts.Add(PolicyFact.ArtifactHasSbom, artifact.Provenance.HasSbom);
            facts.Add(PolicyFact.ArtifactSourceRepository, artifact.Provenance.SourceRepository);
        }

        return facts.Build();
    }
}
