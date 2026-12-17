using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// One place in an environment where something is deployed (ADR005): what it <i>should</i> be, what it <i>is</i>, and
/// whether it exists at all. A workload placed in a slot is a <see cref="WorkloadInstance"/>. A level of the
/// environment's own blueprint is an <see cref="EnvironmentInstance"/>.
/// </summary>
/// <remarks>
/// Each type is a class of its own, so a rule for one type is written on that type, not switched on
/// <see cref="Type"/> (ADR003).
/// </remarks>
public abstract class Instance : OwnedEntity<Principal, Group>, IAggregateRoot
{
    public InstanceType Type { get; private set; }

    public EntityRef EnvironmentRef { get; private set; } = null!;

    public InstanceLifecycle Lifecycle { get; protected set; }

    public DateTimeOffset? DesiredSetAt { get; protected set; }
    public DateTimeOffset? ObservedAt { get; protected set; }
    public DateTimeOffset? LastHealthyAt { get; protected set; }

    /// <summary>How many deployments an instance keeps, counting the one that stands.</summary>
    public const int DeploymentsKept = 20;

    private readonly List<Deployment> _deployments = [];

    /// <summary>
    /// The deployments made here, oldest first, and only the last <see cref="DeploymentsKept"/>. Each one replaced the
    /// one before it and records how it ended.
    /// </summary>
    public IReadOnlyList<Deployment> Deployments => _deployments.AsReadOnly();

    /// <summary>What stands here now, or null where nothing does: never deployed, or taken away.</summary>
    public Deployment? Deployment => _deployments.LastOrDefault(deployment => deployment.Stands);

    /// <summary>
    /// Whether what stands here was built through <paramref name="targetRef"/>: its standing deployment ran against it,
    /// or configured a provider from it. Its resources, and the state that records them, are then in that target's
    /// place.
    /// </summary>
    public virtual bool StandsOn(EntityRef targetRef) =>
        Lifecycle != InstanceLifecycle.TornDown
        && Deployment is { } standing
        && (standing.ExecutionTargetRef == targetRef
            || (standing.ToolContext is ModuleContext { Providers: var providers }
                && providers.Any(provider => provider.TargetRef == targetRef)));

    /// <summary>The kept deployment that the group execution <paramref name="madeById"/> made here.</summary>
    public Deployment? FindDeployment(Guid madeById) => _deployments.FirstOrDefault(deployment => deployment.MadeBy.Id == madeById);

    /// <summary>
    /// Whether a rollback may return to <paramref name="deployment"/>: it ran a build and was replaced
    /// (<see cref="Deployment.CanBeReturnedTo"/>), and it ran something other than what stands — another build, spec
    /// version or blueprint version (ADR012). Returning to what stands already would deploy the same again.
    /// </summary>
    public bool CanRollBackTo(Deployment deployment) =>
        deployment.CanBeReturnedTo && Deployment is { } standing && !RunsTheSame(deployment, standing);

    /// <summary>
    /// The first change to what stands here after <paramref name="since"/>: an apply that completed, or a teardown that
    /// took away what stood. Null where nothing changed. A plan made before it planned against something else.
    /// </summary>
    public StandingChange? FirstChangeSince(DateTimeOffset since) =>
        _deployments
            .SelectMany<Deployment, StandingChange>(deployment =>
            [
                new StandingChange(deployment.DeployedAt, TornDown: false),
                .. deployment is { Ending: DeploymentEnding.Decommissioned, EndedAt: { } ended }
                    ? [new StandingChange(ended, TornDown: true)]
                    : Array.Empty<StandingChange>()
            ])
            .Where(change => change.At > since)
            .OrderBy(change => change.At)
            .FirstOrDefault();

    /// <summary>Whether two deployments ran the same build, spec version and blueprint version.</summary>
    internal static bool RunsTheSame(Deployment one, Deployment other) =>
        one.ArtifactRef == other.ArtifactRef && one.SpecVersionRef == other.SpecVersionRef
        && one.BlueprintVersionRef == other.BlueprintVersionRef;

    // EF Core
    protected Instance() { }

    protected Instance(InstanceType type, EntityRef environmentRef, Guid ownerId, Guid? createdById)
        : base(ownerId, createdById)
    {
        if (!Enum.IsDefined(type))
            throw new OrchestratorDomainException($"Invalid instance type '{type}'.");
        if (environmentRef is null || environmentRef.Type != DeliveryEntityTypes.Environment)
            throw new OrchestratorDomainException("An instance must reference an environment.");

        Id = Guid.CreateVersion7();
        Type = type;
        EnvironmentRef = environmentRef;
        DesiredSetAt = DateTimeOffset.UtcNow;
        Lifecycle = InstanceLifecycle.Pending;
    }

    /// <summary>
    /// True when what stands here is not what it is asked to be, so a build or a deploy would change it (ADR005). It is
    /// not drift: nothing changed outside Lembos.
    /// </summary>
    public abstract bool IsOutOfDate { get; }

    /// <summary>
    /// Whether the instance is live. <b>Not whether work may land here</b>: that is <see cref="SlotInstance.State"/>.
    /// </summary>
    public bool IsLive => Lifecycle == InstanceLifecycle.Live;

    public abstract EntityRef ToRef();

    // ── Deployments ──

    /// <summary>
    /// Records what a completed apply left standing here. What stood before ends as replaced, or as rolled back when
    /// <paramref name="rollsBack"/> is true. The same apply recorded again changes nothing.
    /// </summary>
    public void RecordDeployment(Deployment deployment, bool rollsBack, Guid? modifiedByUserId)
    {
        ArgumentNullException.ThrowIfNull(deployment);

        if (!deployment.Stands)
            throw new OrchestratorDomainException("A deployment is recorded as it is made, standing.");
        if (_deployments.Any(recorded => recorded.MadeBy == deployment.MadeBy))
            return;

        var replaced = Deployment;

        End(rollsBack ? DeploymentEnding.RolledBack : DeploymentEnding.Replaced, deployment.MadeBy, deployment.DeployedAt);
        _deployments.Add(deployment);

        // Oldest first: what is forgotten is what ended longest ago, never what stands.
        if (_deployments.Count > DeploymentsKept)
            _deployments.RemoveRange(0, _deployments.Count - DeploymentsKept);

        Touch(modifiedByUserId);
        Replaced(replaced);
    }

    /// <summary>
    /// Lets a type act when a deployment replaces <paramref name="replaced"/>, the one that stood before. The base does
    /// nothing.
    /// </summary>
    protected virtual void Replaced(Deployment? replaced)
    {
    }

    /// <summary>
    /// Records that a teardown, <paramref name="endedBy"/>, took away what stood here. When nothing stands, nothing
    /// changes.
    /// </summary>
    public void Decommission(EntityRef endedBy, DateTimeOffset at, Guid? modifiedByUserId)
    {
        ArgumentNullException.ThrowIfNull(endedBy);

        if (!End(DeploymentEnding.Decommissioned, endedBy, at))
            return;

        Touch(modifiedByUserId);
    }

    private bool End(DeploymentEnding ending, EntityRef endedBy, DateTimeOffset at)
    {
        var standing = _deployments.FindLastIndex(deployment => deployment.Stands);

        if (standing < 0)
            return false;

        _deployments[standing] = _deployments[standing].EndedWith(ending, endedBy, at);
        return true;
    }
}

/// <summary>A change to what stands at an instance: what was built there, or what a teardown took away.</summary>
/// <param name="TornDown">Whether a teardown took away what stood; otherwise an apply built something.</param>
public sealed record StandingChange(DateTimeOffset At, bool TornDown);
