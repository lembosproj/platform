using Lembos.Core.Automation;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Plans, and changes nothing, what publishing a draft version of an environment would change (ADR012): a
/// <see cref="PreviewStepGroup"/> for each built level whose build the draft changes.
/// </summary>
/// <remarks>
/// It plans against the real state, because a plan against an empty workspace would say that everything is created.
/// Its tools read and lock the state the levels keep, and never write it.
/// </remarks>
public sealed class DraftVersionPreviewWorkflow : InstanceWorkflow
{
    // EF Core
    private DraftVersionPreviewWorkflow() { }

    private DraftVersionPreviewWorkflow(
        EntityRef environment, IReadOnlyList<PreviewStepGroup> groups, string draftContentHash, Guid? createdById)
        : base(WorkflowType.DraftVersionPreview, environment, groups, createdById)
    {
        DraftContentHash = draftContentHash;
    }

    /// <summary>
    /// What an apply of the draft would be judged by besides plan time. The policy step of each of its groups records
    /// it, and never fails or waits on it.
    /// </summary>
    public override PolicyEvaluationPhase GatePhase => PolicyEvaluationPhase.BeforeDeploy;

    /// <summary>The draft version it previews: the one each of its groups is pinned to.</summary>
    public EntityRef DraftVersionRef => InstanceStepGroups[0].EnvironmentVersionRef!;

    /// <summary>The draft's content hash when the preview was made.</summary>
    public string DraftContentHash { get; private set; } = null!;

    /// <summary>
    /// Whether it answers for the draft as the draft is now: made for this draft, which has not changed since. An edit
    /// that is undone again makes it answer once more, since the content is the same.
    /// </summary>
    public bool IsCurrentFor(Guid draftVersionId, string? draftContentHash) =>
        DraftVersionRef.Id == draftVersionId && string.Equals(DraftContentHash, draftContentHash, StringComparison.Ordinal);

    /// <param name="groups">A group per built level the draft changes, each pinned to the draft.</param>
    public static DraftVersionPreviewWorkflow For(
        EntityRef environment, IReadOnlyList<PreviewStepGroup> groups, string draftContentHash, Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentException.ThrowIfNullOrWhiteSpace(draftContentHash);

        if (environment.Type != DeliveryEntityTypes.Environment)
            throw new OrchestratorDomainException("A draft version's preview plans an environment.");

        if (groups.Count == 0)
            throw new OrchestratorDomainException("A draft version's preview plans at least one level.");

        if (groups.Any(group => group.EnvironmentRef != environment))
            throw new OrchestratorDomainException("A draft version's preview plans levels of its own environment.");

        if (groups.Select(group => group.EnvironmentVersionRef).Distinct().Count() > 1)
            throw new OrchestratorDomainException("A draft version's preview plans one draft.");

        return new DraftVersionPreviewWorkflow(environment, groups, draftContentHash, createdById);
    }
}
