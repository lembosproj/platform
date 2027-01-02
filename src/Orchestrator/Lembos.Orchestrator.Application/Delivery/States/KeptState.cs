using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Application.Delivery.States;

/// <summary>What the state the platform keeps for a placement says of it.</summary>
internal static class KeptState
{
    /// <summary>
    /// Whether the state kept for <paramref name="instance"/> records no resources, so a teardown there has nothing to
    /// lose (<see cref="WorkloadInstance.GraceBeforeDestroy"/>). False for a chart, and for state kept in a target: the
    /// platform does not read those.
    /// </summary>
    internal static async ValueTask<bool> HoldsNothingAsync(
        WorkloadInstance instance, IStateFileReader stateFiles, CancellationToken ct) =>
        instance.Deployment?.ToolContext is ModuleContext { State: PlatformState } module
        && await stateFiles.GetByAddressAsync(module.StateAddress, ct) is { HoldsNothing: true };
}
