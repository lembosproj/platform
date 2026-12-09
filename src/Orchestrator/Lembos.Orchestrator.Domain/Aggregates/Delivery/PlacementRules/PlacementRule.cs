using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.Aggregates.Organization;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.PlacementRules;

/// <summary>
/// Which workloads may be placed into which environments: a <see cref="WorkloadSelector"/>, a
/// <see cref="EnvironmentSelector"/>, a <see cref="Mode"/> that says whether the pair is admitted, and optionally
/// the <see cref="AllowedSlots"/> an admitted workload may occupy.
/// </summary>
/// <remarks>
/// It admits and does not place: the spec version's placement intent names the slots (ADR005).
/// </remarks>
public class PlacementRule : OwnedEntity<Principal, Group>, IAggregateRoot, IHasQualifiedName, IArchivable
{
    public QualifiedName Name { get; private set; } = null!;
    public string? Description { get; private set; }
    public PlacementRuleStatus Status { get; private set; }

    /// <inheritdoc />
    public bool IsArchived => Status == PlacementRuleStatus.Archived;

    public WorkloadSelector WorkloadSelector { get; private set; } = null!;
    public EnvironmentSelector EnvironmentSelector { get; private set; } = null!;

    public PlacementMode Mode { get; private set; }

    private readonly List<SlotReference> _allowedSlots = [];

    /// <summary>
    /// The concrete slots an admitted workload may occupy: a ceiling, not a decision. Empty, the ordinary case, permits
    /// any slot. Always empty on a <see cref="PlacementMode.Deny"/> rule.
    /// </summary>
    public IReadOnlyList<SlotReference> AllowedSlots => _allowedSlots.AsReadOnly();

    public bool RestrictsSlots => _allowedSlots.Count > 0;

    /// <summary>
    /// Breaks a tie when two matching rules have equal specificity. Higher wins. Without it, storage order would
    /// decide.
    /// </summary>
    public int Priority { get; private set; }

    // EF Core
    protected PlacementRule() { }

    public PlacementRule(
        QualifiedName name,
        Guid ownerId,
        WorkloadSelector workloadSelector,
        EnvironmentSelector environmentSelector,
        PlacementMode mode,
        IEnumerable<SlotReference>? allowedSlots,
        int priority,
        string? description,
        Guid? createdById)
        : base(ownerId, createdById)
    {
        if (name is null)
            throw new OrchestratorDomainException("Placement rule name is required.");
        if (!Enum.IsDefined(mode))
            throw new OrchestratorDomainException($"Invalid placement mode '{mode}'.");

        Id = Guid.CreateVersion7();
        Name = name;
        WorkloadSelector = workloadSelector
            ?? throw new OrchestratorDomainException("A placement rule needs a workload selector.");
        EnvironmentSelector = environmentSelector
            ?? throw new OrchestratorDomainException("A placement rule needs an environment selector.");
        Mode = mode;

        // A Deny rule caps nothing, because nothing gets through it to cap. Carrying one would be a
        // value no reader can act on and every reader has to wonder about.
        var slots = NormaliseSlots(allowedSlots);

        if (mode == PlacementMode.Deny && slots.Count > 0)
        {
            throw new OrchestratorDomainException(
                "A Deny rule cannot restrict slots — nothing it refuses has slots to restrict.");
        }

        _allowedSlots.AddRange(slots);

        Priority = priority;
        Description = description;
        Status = PlacementRuleStatus.Active;

        RaiseDomainEvent(new PlacementRuleCreatedDomainEvent(Id, name.ToString(), mode.ToString()));
    }

    public static PlacementRule CreateSeeded(
        Guid id,
        QualifiedName name,
        Guid ownerId,
        WorkloadSelector workloadSelector,
        EnvironmentSelector environmentSelector,
        PlacementMode mode,
        IEnumerable<SlotReference>? allowedSlots,
        int priority,
        string? description,
        Guid? createdById)
    {
        var rule = new PlacementRule(
            name, ownerId, workloadSelector, environmentSelector, mode, allowedSlots, priority,
            description, createdById)
        {
            Id = id
        };

        return rule;
    }

    public EntityRef ToRef() => EntityRef.To(DeliveryEntityTypes.PlacementRule, Id);

    public bool IsActive => Status == PlacementRuleStatus.Active;

    public bool Admits => Mode == PlacementMode.Allow;

    /// <summary>
    /// How narrow this rule is, over both sides together. The workload side outweighs the environment side, so a rule
    /// about one component in any production beats a rule about anything in one named environment.
    /// </summary>
    public int Specificity => (WorkloadSelector.Specificity * 8) + EnvironmentSelector.Specificity;

    /// <summary>
    /// The slots of <paramref name="wanted"/>, all declared by <paramref name="environmentRef"/>, that this rule
    /// permits, in the order given.
    /// </summary>
    public IReadOnlyList<SlotDefinition> PermittedOf(
        EntityRef environmentRef,
        IReadOnlyList<SlotDefinition> wanted)
    {
        ArgumentNullException.ThrowIfNull(environmentRef);
        ArgumentNullException.ThrowIfNull(wanted);

        return _allowedSlots.Count == 0
            ? wanted
            : [.. wanted.Where(slot => _allowedSlots.Contains(new SlotReference(environmentRef, slot.Name)))];
    }

    // ── Mutations ──

    public void UpdateWorkloadSelector(WorkloadSelector selector, Guid? modifiedByUserId)
    {
        if (selector is null)
            throw new OrchestratorDomainException("A placement rule needs a workload selector.");
        if (WorkloadSelector == selector)
            return;

        WorkloadSelector = selector;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PlacementRuleChangedDomainEvent(Id, Name.ToString()));
    }

    public void UpdateEnvironmentSelector(EnvironmentSelector selector, Guid? modifiedByUserId)
    {
        if (selector is null)
            throw new OrchestratorDomainException("A placement rule needs an environment selector.");
        if (EnvironmentSelector == selector)
            return;

        EnvironmentSelector = selector;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PlacementRuleChangedDomainEvent(Id, Name.ToString()));
    }

    /// <summary>Sets or lifts the slot restriction. Empty lifts it.</summary>
    public void UpdateAllowedSlots(IEnumerable<SlotReference>? allowedSlots, Guid? modifiedByUserId)
    {
        var slots = NormaliseSlots(allowedSlots);

        if (slots.Count > 0 && Mode == PlacementMode.Deny)
        {
            throw new OrchestratorDomainException(
                "A Deny rule cannot restrict slots — nothing it refuses has slots to restrict.");
        }

        if (_allowedSlots.SequenceEqual(slots))
            return;

        _allowedSlots.Clear();
        _allowedSlots.AddRange(slots);
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PlacementRuleChangedDomainEvent(Id, Name.ToString()));
    }

    public void ChangeMode(PlacementMode mode, Guid? modifiedByUserId)
    {
        if (!Enum.IsDefined(mode))
            throw new OrchestratorDomainException($"Invalid placement mode '{mode}'.");
        if (Mode == mode)
            return;

        // The same invariant the constructor holds: a Deny carrying a slot list is a value no reader can
        // act on. Clearing the list is left to the author rather than done here, so a slot list is never
        // lost as a side effect of an unrelated edit.
        if (mode == PlacementMode.Deny && _allowedSlots.Count > 0)
        {
            throw new OrchestratorDomainException(
                "A Deny rule cannot restrict slots — clear this rule's slot list before making it a Deny.");
        }

        Mode = mode;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PlacementRuleChangedDomainEvent(Id, Name.ToString()));
    }

    public void ChangePriority(int priority, Guid? modifiedByUserId)
    {
        if (Priority == priority)
            return;

        Priority = priority;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PlacementRuleChangedDomainEvent(Id, Name.ToString()));
    }

    public void UpdateDescription(string? description, Guid? modifiedByUserId)
    {
        if (Description == description)
            return;

        Description = description;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PlacementRuleDescriptionChangedDomainEvent(Id, Name.ToString()));
    }

    public void Rename(QualifiedName newName, Guid? modifiedByUserId)
    {
        if (newName is null)
            throw new OrchestratorDomainException("Placement rule name is required.");
        if (Name == newName)
            return;

        var oldName = Name;
        Name = newName;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PlacementRuleRenamedDomainEvent(Id, oldName.ToString(), newName.ToString()));
    }

    public void Suspend(string reason, Guid? modifiedByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("A reason is required to suspend a placement rule.");
        if (Status == PlacementRuleStatus.Archived)
            throw new OrchestratorDomainException(
                $"Placement rule '{Name}' is archived and cannot be suspended.");
        if (Status == PlacementRuleStatus.Suspended)
            throw new OrchestratorDomainException($"Placement rule '{Name}' is already suspended.");

        Status = PlacementRuleStatus.Suspended;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PlacementRuleSuspendedDomainEvent(Id, Name.ToString(), reason));
    }

    public void Resume(Guid? modifiedByUserId)
    {
        if (Status != PlacementRuleStatus.Suspended)
            throw new OrchestratorDomainException($"Placement rule '{Name}' is not suspended.");

        Status = PlacementRuleStatus.Active;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PlacementRuleResumedDomainEvent(Id, Name.ToString()));
    }

    public void Archive(string reason, Guid? modifiedByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new OrchestratorDomainException("A reason is required to archive a placement rule.");
        if (Status == PlacementRuleStatus.Archived)
            throw new OrchestratorDomainException($"Placement rule '{Name}' is already archived.");

        Status = PlacementRuleStatus.Archived;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PlacementRuleArchivedDomainEvent(Id, Name.ToString(), reason));
    }

    public void Restore(Guid? modifiedByUserId)
    {
        if (Status != PlacementRuleStatus.Archived)
            throw new OrchestratorDomainException($"Placement rule '{Name}' is not archived.");

        Status = PlacementRuleStatus.Active;
        Touch(modifiedByUserId);
        RaiseDomainEvent(new PlacementRuleRestoredDomainEvent(Id, Name.ToString()));
    }

    // De-duplicated and sorted, so two rules listing the same slots in a different order are the same
    // rule and an unchanged edit is recognised as one.
    private static List<SlotReference> NormaliseSlots(IEnumerable<SlotReference>? slots) =>
        [.. (slots ?? []).Distinct().OrderBy(slot => slot.ToString(), StringComparer.Ordinal)];
}
