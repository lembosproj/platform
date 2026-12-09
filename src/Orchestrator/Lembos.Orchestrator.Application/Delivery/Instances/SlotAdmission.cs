using Lembos.Core.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>
/// Whether a slot's realisation takes work: new placements, rollouts to what is already there, and the
/// reason when it does not.
/// </summary>
internal static class SlotAdmission
{
    /// <summary>
    /// Whether a <b>new</b> placement may land in this realisation's slot: it stands, the version in force still
    /// declares it, and it is schedulable.
    /// </summary>
    internal static bool AcceptsNewWork(
        Domain.Aggregates.Delivery.Environments.Environment environment,
        SlotInstance instance) =>
        instance is { IsStanding: true, IsSchedulable: true } && environment.EffectiveVersion?.FindSlot(instance.SlotName) is not null;

    /// <summary>
    /// Whether work already here may be rolled out to: it stands, and the slot is still declared and not draining. A
    /// cordoned slot takes rollouts, because "what is here stays" includes keeping it current. A draining slot is being
    /// emptied, and a new build there would undo the drain.
    /// </summary>
    internal static bool TakesRollouts(
        Domain.Aggregates.Delivery.Environments.Environment environment,
        SlotInstance instance) =>
        instance is { IsStanding: true, State: not SlotStatus.Draining }
        && environment.EffectiveVersion?.FindSlot(instance.SlotName) is not null;

    /// <summary>Why a realisation refuses new work, in the words an operator needs.</summary>
    internal static string WhyNotSchedulable(
        Domain.Aggregates.Delivery.Environments.Environment environment,
        SlotInstance instance) =>
        !instance.IsLive
            ? $"Slot '{instance.SlotName}' of '{environment.Name}' is {instance.Lifecycle}, not live"
            : !instance.IsStanding
                ? $"Slot '{instance.SlotName}' of '{environment.Name}' has not been built yet — only the shared landing zone stands"
            : environment.EffectiveVersion?.FindSlot(instance.SlotName) is not null
                ? $"Slot '{instance.SlotName}' of '{environment.Name}' is {instance.State.ToString().ToLowerInvariant()}"
                : $"Slot '{instance.SlotName}' of '{environment.Name}' is no longer declared";
}
