using Lembos.Core.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using static Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows.InstanceWorkflow;

namespace Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;

/// <summary>
/// Waits for one slot to empty (ADR012). Its step <c>empty</c> waits while placements are in the slot and passes when
/// the last one has left. It holds the slot meanwhile, so no other work acts there.
/// </summary>
/// <remarks>
/// The drain moves nothing for the owners of the placements. They leave by a spec version without the slot, or by
/// tearing their placements down.
/// </remarks>
public sealed class DrainStepGroup : StepGroup
{
    // EF Core
    private DrainStepGroup() { }

    public DrainStepGroup(EntityRef slotRef, string slotName, bool endsSlot)
        : base(StepGroupType.Drain, KeyOf(slotName), $"Drain slot {NameOf(slotName)}", StepsFor(endsSlot), dependsOn: null)
    {
        ArgumentNullException.ThrowIfNull(slotRef);

        if (slotRef.Type != DeliveryEntityTypes.EnvironmentInstance)
            throw new OrchestratorDomainException("A drain step group drains a slot's instance.");

        SlotRef = slotRef;
        SlotName = NameOf(slotName);
        EndsSlot = endsSlot;
    }

    /// <summary>The slot's instance, which it holds while it runs.</summary>
    public EntityRef SlotRef { get; private set; } = null!;

    public string SlotName { get; private set; } = null!;

    /// <summary>
    /// Whether it also ends the slot once it is empty, with a <c>decommission</c> step. A slot torn down with no level
    /// of its own needs this, since there is nothing to destroy.
    /// </summary>
    public bool EndsSlot { get; private set; }

    public override EntityRef? Holds => SlotRef;

    /// <summary><c>drain-</c> and the slot's name, unique beside the slot's own <c>slot-</c> group.</summary>
    public static string KeyOf(string slotName) => $"drain-{NameOf(slotName)}";

    private static string NameOf(string slotName) =>
        string.IsNullOrWhiteSpace(slotName)
            ? throw new OrchestratorDomainException("A drain step group names its slot.")
            : slotName.Trim().ToLowerInvariant();

    private static IReadOnlyList<Step> StepsFor(bool endsSlot) =>
        endsSlot
            ?
            [
                new Step(Keys.Empty, WorkflowStepType.AwaitEmpty, "Empty"),
                new Step(Keys.Decommission, WorkflowStepType.Decommission, "Decommission", [Keys.Empty])
            ]
            : [new Step(Keys.Empty, WorkflowStepType.AwaitEmpty, "Empty")];
}
