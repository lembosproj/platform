using Lembos.Core;
using Lembos.Core.Automation;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Deploys what a release ships at its instances (ADR012, ADR015): a component's build or a resource's spec version
/// along its path, a component's rollback, and the version in force redeployed at one instance.
/// </summary>
public sealed class ReleaseWorkflow : InstanceWorkflow
{
    // EF Core
    private ReleaseWorkflow() { }

    private ReleaseWorkflow(EntityRef subject, IReadOnlyList<StepGroup> groups, Guid? createdById)
        : base(WorkflowType.Release, subject, groups, createdById)
    {
    }

    public override PolicyEvaluationPhase GatePhase => PolicyEvaluationPhase.BeforeDeploy;

    /// <summary>When it first deployed in a production environment; null until it has.</summary>
    public DateTimeOffset? ReachedProductionAt { get; private set; }

    /// <summary>The spec version it releases along its path; null where it follows no path.</summary>
    public EntityRef? SpecVersionRef { get; private set; }

    /// <summary>The build a component's release ships along its path; null for a resource, or where it follows no path.</summary>
    public EntityRef? ArtifactRef { get; private set; }

    /// <summary>What a release along a path is called: unique among releases; null where it follows no path.</summary>
    public string? Name { get; private set; }

    /// <summary>What the person who made it said it is for; null where they said nothing.</summary>
    public string? Description { get; private set; }

    /// <summary>When a person gave it up; null while nobody has.</summary>
    public DateTimeOffset? AbandonedAt { get; private set; }

    public Guid? AbandonedById { get; private set; }

    public string? AbandonReason { get; private set; }

    /// <summary>
    /// Whether it redeploys the version in force at one instance: it follows no path, and returns to no earlier
    /// deployment (ADR012).
    /// </summary>
    public bool Redeploys => !WalksPath && !InstanceStepGroups.OfType<ReleaseStepGroup>().Any(group => group.IsRollback);

    /// <param name="artifactRef">The build a component's release ships; none for a resource's.</param>
    public static ReleaseWorkflow AlongPath(
        EntityRef subject,
        EntityRef specVersionRef,
        IReadOnlyList<StepGroup> groups,
        Guid? createdById,
        string name,
        EntityRef? artifactRef = null,
        string? description = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(specVersionRef);
        ArgumentNullException.ThrowIfNull(groups);

        if (string.IsNullOrWhiteSpace(name))
            throw new OrchestratorDomainException("A release needs a name.");

        if (subject.Type == CatalogEntityTypes.Component && artifactRef is null)
            throw new OrchestratorDomainException("A component's release needs the build it ships.");

        if (subject.Type != CatalogEntityTypes.Component && artifactRef is not null)
            throw new OrchestratorDomainException("Only a component's release ships a build.");

        if (!groups.Any(group => group is DestinationStepGroup))
            throw new OrchestratorDomainException("A release along a path needs at least one destination.");

        var gates = groups.OfType<DestinationStepGroup>().ToList();

        if (gates.FirstOrDefault(entry => !entry.Exits && gates.All(exit => exit.Key != DestinationStepGroup.ExitKeyOf(entry))) is { } open)
            throw new OrchestratorDomainException($"Destination '{open.Key}' has no exit gate.");

        if (groups.FirstOrDefault(group => group is not (DestinationStepGroup or ReleaseStepGroup or TeardownStepGroup)) is { } other)
            throw new OrchestratorDomainException($"A release along a path cannot have {Article.Before(other.Type)} group.");

        if (groups.OfType<ReleaseStepGroup>().FirstOrDefault(group => group.IsRollback) is { } rollback)
            throw new OrchestratorDomainException($"A release along a path cannot have a rollback group ('{rollback.Key}').");

        if (groups.OfType<ReleaseStepGroup>().Any(group => group.SpecVersionRef != specVersionRef))
            throw new OrchestratorDomainException("All deploy groups of a release must use the release's spec version.");

        if (groups.OfType<ReleaseStepGroup>().Any(group => group.ArtifactRef != artifactRef))
            throw new OrchestratorDomainException("All deploy groups of a release must deploy the release's build.");

        return new ReleaseWorkflow(subject, groups.ToList(), createdById)
        {
            SpecVersionRef = specVersionRef,
            ArtifactRef = artifactRef,
            Name = name.Trim(),
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim()
        };
    }

    /// <summary>
    /// Records that a person gave the release up, saying why. Its groups that have not ended are then cancelled with
    /// that reason. Refused once it reached production: what is deployed there is the release's, and stopping now would
    /// leave the path half walked with no way to say that was meant.
    /// </summary>
    public void Abandon(string reason, Guid byId)
    {
        if (!WalksPath)
            throw new OrchestratorDomainException("Only a release along a path is abandoned. Cancel this work instead.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("Abandoning a release must say why.");
        if (ReachedProductionAt is not null)
            throw new OrchestratorDomainException($"Release '{Name}' has reached production, so it cannot be abandoned.");
        if (LatestAttempt?.Status is not AttemptStatus.Running)
            throw new OrchestratorDomainException($"Release '{Name}' has ended, so there is nothing to abandon.");

        AbandonedAt = DateTimeOffset.UtcNow;
        AbandonedById = byId;
        AbandonReason = reason.Trim();

        Touch(byId);
        RaiseDomainEvent(new ReleaseWorkflowAbandonedDomainEvent(Id, Subject.Type, Subject.Id, Name!, AbandonReason));
    }

    /// <summary>
    /// An abandoned release is never retried: a person gave it up on purpose. A new release of the same build takes it
    /// up again.
    /// </summary>
    public override string? RetryRefusal() =>
        AbandonedAt is null ? null : $"Release '{Name}' was abandoned: {AbandonReason}. Make a new release to take it up again.";

    public void Place(string groupKey, EntityRef instanceRef, Guid? byId)
    {
        if (FindGroup(groupKey) is not ReleaseStepGroup group)
            throw new OrchestratorDomainException($"Group '{groupKey}' is not a deploy group, so it has no placement.");

        if (group.InstanceRef == instanceRef)
            return;

        group.Bind(instanceRef);
        Touch(byId);
    }

    /// <summary>Records that it first deployed in a production environment, once.</summary>
    public void MarkReachedProduction(Guid? byId)
    {
        if (ReachedProductionAt is not null)
            return;

        ReachedProductionAt = DateTimeOffset.UtcNow;
        Touch(byId);
        RaiseDomainEvent(new ReleaseReachedProductionDomainEvent(Id, Subject.Type, Subject.Id));
    }

    /// <summary>
    /// Returns a component's instance to an earlier deployment: its build and spec version, deployed again by
    /// <paramref name="group"/>, which names the deployment it returns to.
    /// </summary>
    public static ReleaseWorkflow RollBack(EntityRef component, ReleaseStepGroup group, Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(group);

        if (!group.IsRollback)
            throw new OrchestratorDomainException("A rollback names the deployment it returns to.");

        return For(component, [group], createdById);
    }

    /// <summary>
    /// Redeploys the spec version in force at one instance: the same version, and for a component the same build,
    /// planned and applied again by <paramref name="group"/>. It makes no new version.
    /// </summary>
    public static ReleaseWorkflow Redeploy(EntityRef subject, ReleaseStepGroup group, Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(group);

        if (group.IsRollback)
            throw new OrchestratorDomainException("Redeploying a version returns to no earlier deployment. Ask for a rollback instead.");
        if (group.SpecVersionRef is null)
            throw new OrchestratorDomainException("Redeploying a version names the spec version it runs.");

        return For(subject, [group], createdById);
    }

    public static ReleaseWorkflow For(EntityRef subject, IReadOnlyList<ReleaseStepGroup> groups, Guid? createdById)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return new ReleaseWorkflow(subject, groups, createdById);
    }
}
