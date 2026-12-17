using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// One slot of one environment: what it <i>should</i> be (<see cref="EnvironmentInstance.Desired"/>), what it <i>is</i>
/// (<see cref="EnvironmentInstance.Observed"/>), the targets it is bound to, and what building it produced.
/// </summary>
/// <remarks>
/// <b>The binding is what this aggregate exists to keep stable.</b> <see cref="Targets"/> are decided once, when the
/// instance is realised, so an edit to the version cannot move work that is already running.
/// </remarks>
public sealed class SlotInstance : EnvironmentInstance
{
    public string SlotName { get; private set; } = null!;

    /// <summary>When the slot was first bound, or bound again when reinstated; null until realised.</summary>
    public DateTimeOffset? TargetBoundAt { get; private set; }

    private readonly List<EnvironmentTarget> _targets = [];

    /// <summary>
    /// Every target this slot is bound to, each under the key a module asks for it by (ADR011). A key bound once keeps
    /// its target (see <see cref="BindTargets"/>).
    /// </summary>
    public IReadOnlyList<EnvironmentTarget> Targets => _targets.AsReadOnly();

    /// <summary>
    /// The targets this slot reaches: what it is bound to, and each target in <paramref name="named"/>, its version's
    /// set for it, under a key it is not bound to yet. It is bound to those when next built.
    /// </summary>
    public IReadOnlyList<EnvironmentTarget> Reaching(IReadOnlyList<EnvironmentTarget> named)
    {
        ArgumentNullException.ThrowIfNull(named);

        return
        [
            .. _targets
                .Concat(named.Where(target => _targets.All(bound => bound.Key != target.Key)))
                .OrderBy(target => target.Key.ToString(), StringComparer.Ordinal)
        ];
    }

    /// <summary>Whether anything was built through <paramref name="targetRef"/> here, under any key.</summary>
    public bool IsBoundTo(EntityRef targetRef) => _targets.Any(target => target.TargetRef == targetRef);

    /// <remarks>A slot also stands on every target it is bound to, under any key, until it is torn down.</remarks>
    public override bool StandsOn(EntityRef targetRef) =>
        base.StandsOn(targetRef) || (Lifecycle != InstanceLifecycle.TornDown && IsBoundTo(targetRef));

    private readonly List<EnvironmentOutput> _realizationOutputs = [];

    /// <summary>
    /// What the environment's levels produced, such as a vpc id, subnet ids, a cluster endpoint or a namespace. The
    /// declared half of <c>environment.outputs.*</c> is on the environment version.
    /// </summary>
    public IReadOnlyList<EnvironmentOutput> RealizationOutputs => _realizationOutputs.AsReadOnly();

    // EF Core
    private SlotInstance() { }

    protected override string? Slot => SlotName;

    public SlotInstance(
        EntityRef environmentRef,
        string slotName,
        EnvironmentDesiredState desired,
        Guid ownerId,
        Guid? createdById)
        : base(InstanceType.Slot, environmentRef, desired, ownerId, createdById)
    {
        if (string.IsNullOrWhiteSpace(slotName))
            throw new OrchestratorDomainException("A slot instance must name a slot.");

        SlotName = slotName.Trim().ToLowerInvariant();

        RaiseDomainEvent(new EnvironmentInstanceCreatedDomainEvent(
            Id, environmentRef.Id, SlotName, desired.EnvironmentVersionRef.Id));
    }

    /// <summary>
    /// Whether the slot stands: it is live, and its slot level was built at least once when its version declares one.
    /// Work lands on the slot's level (a component's cluster, a resource's account), not on the landing zone.
    /// </summary>
    public bool IsStanding => IsLive && (Desired.Signature is null || Observed.Signature is not null);

    // ── Intent ──

    /// <summary>
    /// Binds this slot to the targets its version names for it: each key not bound yet.
    /// </summary>
    /// <remarks>
    /// Refuses to move a key that is already bound: moving a live environment is a transition, not a re-resolution. A
    /// key the version stopped naming stays bound, because what was built through it still stands there.
    /// </remarks>
    public void BindTargets(IReadOnlyList<EnvironmentTarget> targets, Guid? modifiedByUserId)
    {
        ArgumentNullException.ThrowIfNull(targets);

        if (targets.Count == 0)
            throw new OrchestratorDomainException($"Environment instance '{SlotName}' is bound to at least one target.");

        var moved = targets
            .Where(target => _targets.FirstOrDefault(bound => bound.Key == target.Key) is { } bound && bound != target)
            .Select(target => target.Key.ToString())
            .ToList();

        if (moved.Count > 0)
        {
            throw new OrchestratorDomainException(
                $"Environment instance '{SlotName}' is already bound for {string.Join(", ", moved)}, to "
                + "other targets. Moving a binding is a transition, not a re-resolution.");
        }

        var added = targets.Where(target => _targets.All(bound => bound.Key != target.Key)).ToList();

        if (added.Count == 0)
            return;

        _targets.AddRange(added);
        TargetBoundAt ??= DateTimeOffset.UtcNow;

        Touch(modifiedByUserId);

        foreach (var target in added)
        {
            RaiseDomainEvent(new EnvironmentInstanceTargetBoundDomainEvent(
                Id, EnvironmentRef.Id, SlotName, target.TargetRef.Id, target.Key.ToString()));
        }
    }

    /// <summary>
    /// Records what the environment's levels produced, replacing the whole set: a level reports everything it made, not
    /// a delta.
    /// </summary>
    public void RecordRealizationOutputs(IEnumerable<EnvironmentOutput> outputs, Guid? modifiedByUserId)
    {
        ArgumentNullException.ThrowIfNull(outputs);

        var replacement = new List<EnvironmentOutput>();

        foreach (var output in outputs.Where(output => output is not null))
        {
            if (replacement.Any(existing => string.Equals(existing.Name, output.Name, StringComparison.Ordinal)))
                throw new OrchestratorDomainException(
                    $"The level reported '{output.Name}' twice. A name has one value.");

            replacement.Add(output);
        }

        if (_realizationOutputs.Count == replacement.Count
            && _realizationOutputs.All(existing => replacement.Contains(existing)))
        {
            return;
        }

        _realizationOutputs.Clear();
        _realizationOutputs.AddRange(replacement);
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentInstanceRealizationOutputsRecordedDomainEvent(
            Id, EnvironmentRef.Id, SlotName,
            [.. replacement.Select(output => output.Name).Order(StringComparer.Ordinal)]));
    }

    /// <summary>The output this slot's levels produced under a name; null when they produced none.</summary>
    public EnvironmentOutput? FindRealizationOutput(string name) =>
        _realizationOutputs.FirstOrDefault(output =>
            string.Equals(output.Name, name, StringComparison.Ordinal));

    // ── Scheduling ──

    /// <summary>The longest reason, in characters, that a cordon or drain may carry.</summary>
    public const int MaxStateReasonLength = 500;

    /// <summary>Whether new work may land in this slot, and whether what stands here may stay.</summary>
    public SlotStatus State { get; private set; } = SlotStatus.Schedulable;

    public bool IsSchedulable => State == SlotStatus.Schedulable;

    /// <summary>
    /// When a draining slot is meant to be empty; null for a drain without a date. It is a note to the owners of what
    /// stands here, never a trigger: past it the platform removes nothing.
    /// </summary>
    public DateTimeOffset? DrainingUntil { get; private set; }

    /// <summary>Why the slot was cordoned or drained, as written by whoever did it; null when none was given.</summary>
    public string? StateReason { get; private set; }

    /// <summary>When the slot last changed state; null for one that has always been schedulable.</summary>
    public DateTimeOffset? StateChangedAt { get; private set; }

    /// <summary>
    /// Stops new placements landing here. What stands here stays and still receives rollouts. Refused while the slot
    /// drains: what stands there has to leave, and a cordon would let it stay.
    /// </summary>
    public void Cordon(string? reason, Guid? modifiedByUserId)
    {
        if (State == SlotStatus.Draining)
        {
            throw new OrchestratorDomainException(
                $"Slot '{SlotName}' is draining, so it cannot be cordoned: what stands there has to leave. Make it "
                + "schedulable again first if it should stay.");
        }

        ChangeState(SlotStatus.Cordoned, drainingUntil: null, reason, modifiedByUserId);
    }

    /// <summary>
    /// Marks the slot as one whose occupants have to leave: nothing new lands here and nothing here is rolled out to.
    /// Draining moves nothing by itself. Asked again, it sets or moves the deadline.
    /// </summary>
    public void Drain(DateTimeOffset? until, string? reason, Guid? modifiedByUserId) =>
        ChangeState(SlotStatus.Draining, until, reason, modifiedByUserId);

    /// <summary>Returns a cordoned or draining slot to schedulable: new placements may land again.</summary>
    public void Uncordon(Guid? modifiedByUserId) =>
        ChangeState(SlotStatus.Schedulable, drainingUntil: null, reason: null, modifiedByUserId);

    private void ChangeState(SlotStatus state, DateTimeOffset? drainingUntil, string? reason, Guid? modifiedByUserId)
    {
        // A slot going away, or gone, takes nothing whatever it is marked; marking it would read as a decision that
        // still mattered.
        if (Lifecycle is InstanceLifecycle.TearingDown or InstanceLifecycle.TornDown)
        {
            throw new OrchestratorDomainException(
                $"Slot '{SlotName}' is {Lifecycle.ToString().ToLowerInvariant()}, so whether work may land on it no "
                + "longer decides anything.");
        }

        var said = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

        if (said is { Length: > MaxStateReasonLength })
        {
            throw new OrchestratorDomainException(
                $"A reason is at most {MaxStateReasonLength} characters; this one has {said.Length}.");
        }

        if (State == state && DrainingUntil == drainingUntil && StateReason == said)
            return;

        var previous = State;
        State = state;
        DrainingUntil = drainingUntil;
        StateReason = said;
        StateChangedAt = DateTimeOffset.UtcNow;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentInstanceSlotStateChangedDomainEvent(
            Id, EnvironmentRef.Id, SlotName, previous.ToString(), state.ToString(), drainingUntil, said));
    }

    // ── Lifecycle ──

    /// <summary>Starts ending the slot: what it built is gone or going. Asked again, it changes nothing.</summary>
    public void StartTerminating(Guid? modifiedByUserId)
    {
        if (Lifecycle == InstanceLifecycle.TornDown)
            throw new OrchestratorDomainException(
                $"Environment instance '{SlotName}' is already terminated.");

        if (Lifecycle == InstanceLifecycle.TearingDown)
            return;

        Lifecycle = InstanceLifecycle.TearingDown;
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentInstanceTerminatingDomainEvent(Id, EnvironmentRef.Id, SlotName));
    }

    public void CompleteTermination(Guid? modifiedByUserId)
    {
        if (Lifecycle == InstanceLifecycle.TornDown)
            return;
        if (Lifecycle != InstanceLifecycle.TearingDown)
            throw new OrchestratorDomainException(
                $"Environment instance '{SlotName}' cannot complete termination from {Lifecycle}.");

        Lifecycle = InstanceLifecycle.TornDown;
        Observed = EnvironmentObservedState.Nothing;

        // A drain or a cordon decides where work may land, and nothing lands on a slot that is gone. Kept, it would
        // read as a decision still in force, and stand in the way of building the slot again (ADR012).
        if (State != SlotStatus.Schedulable)
        {
            State = SlotStatus.Schedulable;
            DrainingUntil = null;
            StateReason = null;
            StateChangedAt = DateTimeOffset.UtcNow;
        }

        // What the levels published went with them. Left in place, the slot would go on offering a cluster
        // endpoint and a namespace that no longer exist to anything that read environment.outputs.*.
        _realizationOutputs.Clear();
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentInstanceTerminatedDomainEvent(Id, EnvironmentRef.Id, SlotName));
    }

    /// <summary>
    /// Brings a torn-down slot back: the same slot, asked to be what the version in force now says, with
    /// nothing standing in it yet.
    /// </summary>
    /// <remarks>
    /// The binding is taken again from the version in force. Nothing stands on the old one, so this is not the move
    /// <see cref="BindTargets"/> refuses: it is where the slot will now be built.
    /// </remarks>
    public void Reinstate(
        EnvironmentDesiredState desired,
        IReadOnlyList<EnvironmentTarget> targets,
        Guid? modifiedByUserId)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(targets);

        if (targets.Count == 0)
            throw new OrchestratorDomainException($"Environment instance '{SlotName}' is bound to at least one target.");

        if (Lifecycle != InstanceLifecycle.TornDown)
        {
            throw new OrchestratorDomainException(
                $"Slot '{SlotName}' is {Lifecycle}. Only a slot that has been torn down can be recreated.");
        }

        ResetTo(desired);
        _realizationOutputs.Clear();
        State = SlotStatus.Schedulable;
        DrainingUntil = null;
        StateReason = null;
        StateChangedAt = null;
        TargetBoundAt = DateTimeOffset.UtcNow;
        _targets.Clear();
        _targets.AddRange(targets);
        Touch(modifiedByUserId);

        RaiseDomainEvent(new EnvironmentInstanceReinstatedDomainEvent(
            Id, EnvironmentRef.Id, SlotName, desired.EnvironmentVersionRef.Id));
    }
}
