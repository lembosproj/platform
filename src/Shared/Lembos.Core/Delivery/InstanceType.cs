namespace Lembos.Core.Delivery;

/// <summary>
/// What an instance is an instance of (ADR005): a workload placed in a slot, or a level of an environment's blueprint.
/// </summary>
public enum InstanceType
{
    /// <summary>A component placed in one slot of one environment.</summary>
    Component = 1,

    /// <summary>A resource placed in one slot of one environment.</summary>
    Resource = 2,

    /// <summary>One slot of an environment, built on its foundation.</summary>
    Slot = 3,

    /// <summary>An environment's foundation: the landing zone that every slot of it is built on.</summary>
    Foundation = 4
}
