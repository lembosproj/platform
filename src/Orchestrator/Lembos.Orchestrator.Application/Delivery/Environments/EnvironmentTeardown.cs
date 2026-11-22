using Lembos.Core.Delivery;

namespace Lembos.Orchestrator.Application.Delivery.Environments;

/// <summary>
/// Whether an environment has anything to tear down. The teardown command refuses by this one rule and the read side
/// reports it, so the Portal never offers a teardown that the server would refuse.
/// </summary>
public static class EnvironmentTeardown
{
    /// <summary>Why nothing can be torn down. Null while a slot or the foundation still stands.</summary>
    /// <param name="environmentName">The environment, as the refusal names it.</param>
    /// <param name="slots">Each slot's lifecycle. A terminated slot no longer stands.</param>
    /// <param name="foundationStands">Whether the foundation has a deployment that stands.</param>
    public static string? Refusal(string environmentName, IEnumerable<InstanceLifecycle> slots, bool foundationStands) =>
        foundationStands || slots.Any(lifecycle => lifecycle is not InstanceLifecycle.Terminated)
            ? null
            : $"Nothing stands in '{environmentName}' to tear down.";
}
