using Lembos.Core;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Builds a blueprint version at a resource's instances or at one level of an environment (ADR012), a
/// <see cref="ProvisionStepGroup"/> per instance.
/// </summary>
/// <remarks>
/// A published environment version goes only into its own environment, so it is provisioned there
/// (<see cref="ForVersion"/>) rather than released.
/// </remarks>
public sealed class ProvisionWorkflow : InstanceWorkflow
{
    // EF Core
    private ProvisionWorkflow() { }

    private ProvisionWorkflow(EntityRef subject, IReadOnlyList<ProvisionStepGroup> groups, Guid? createdById, bool queued)
        : base(WorkflowType.Provision, subject, groups, createdById, queued)
    {
    }

    public override PolicyEvaluationPhase GatePhase => PolicyEvaluationPhase.BeforeDeploy;

    public static ProvisionWorkflow For(EntityRef subject, IReadOnlyList<ProvisionStepGroup> groups, Guid? createdById) =>
        new(subject, groups, createdById, queued: false);

    /// <summary>
    /// Lays out the build of a published version of <paramref name="environment"/>: a gate that waits for its turn,
    /// then the foundation's group and each slot's.
    /// </summary>
    /// <param name="groups">Its levels, pinned to the version it builds, in an order their dependencies allow.</param>
    /// <param name="publishedById">Who published it. The work is theirs, so they never approve its plans.</param>
    public static ProvisionWorkflow ForVersion(
        EntityRef environment, IReadOnlyList<ProvisionStepGroup> groups, Guid? publishedById)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(groups);

        if (environment.Type != DeliveryEntityTypes.Environment)
            throw new OrchestratorDomainException("A version's provision builds an environment.");

        if (groups.FirstOrDefault(group => group.Level is not (InstanceType.Foundation or InstanceType.Slot)) is { } other)
            throw new OrchestratorDomainException($"A version's provision builds the environment's levels, not {Article.Before(other.Level)}.");

        if (groups.Select(group => group.EnvironmentVersionRef).Distinct().Count() > 1
            || groups.Any(group => group.EnvironmentVersionRef is null || group.EnvironmentRef != environment))
            throw new OrchestratorDomainException("A version's provision builds one version of one environment.");

        return new ProvisionWorkflow(environment, groups, publishedById, queued: true);
    }

    /// <summary>The environment version a version's provision builds; null for any other provision.</summary>
    public EntityRef? BuildsVersion =>
        IsQueued ? InstanceStepGroups.Select(group => group.EnvironmentVersionRef).FirstOrDefault() : null;
}
