using Lembos.Core.Delivery;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;

/// <summary>
/// The slots being emptied, read from their instances: what release paths and placement leave out.
/// </summary>
/// <remarks>
/// Whether a slot drains is held on its instance (<see cref="SlotInstance.State"/>), while paths and placement are
/// worked out from environment versions. The application layer reads the instances and passes this in, so paths and
/// placement stay functions of what they are given.
/// </remarks>
public sealed class DrainingSlots
{
    private static readonly IReadOnlySet<string> NoSlots = new HashSet<string>();

    private readonly Dictionary<Guid, HashSet<string>> _byEnvironment;

    private DrainingSlots(IEnumerable<(Guid EnvironmentId, string SlotName)> slots) =>
        _byEnvironment = slots
            .GroupBy(slot => slot.EnvironmentId)
            .ToDictionary(group => group.Key, group => group.Select(slot => slot.SlotName).ToHashSet(StringComparer.Ordinal));

    public static DrainingSlots None { get; } = new([]);

    public static DrainingSlots Of(IEnumerable<SlotInstance> instances)
    {
        ArgumentNullException.ThrowIfNull(instances);

        return new(instances
            .Where(instance => instance.State == SlotStatus.Draining)
            .Select(instance => (instance.EnvironmentRef.Id, instance.SlotName)));
    }

    /// <summary>The names of the draining slots of one environment.</summary>
    public IReadOnlySet<string> In(Guid environmentId) =>
        _byEnvironment.TryGetValue(environmentId, out var slots) ? slots : NoSlots;

    public bool Contains(Guid environmentId, string slotName) => In(environmentId).Contains(slotName);
}
