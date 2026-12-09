namespace Lembos.Core.Delivery;

/// <summary>How an environment is using one of its slots right now.</summary>
/// <remarks>
/// A placement decision, not a description of infrastructure. So it lives on the slot that the version declares, not
/// on the realisation, and changing it rebuilds nothing.
/// </remarks>
public enum SlotStatus
{
    /// <summary>New placements may land here — Kubernetes' word for a node that takes new pods.</summary>
    Schedulable = 1,

    /// <summary>
    /// Nothing new lands here. What is already here stays and can still be rolled out to, as a cordoned node keeps its
    /// pods and takes no new ones.
    /// </summary>
    Cordoned = 2,

    /// <summary>What is here has to leave. A version may stop declaring the slot once it is empty.</summary>
    Draining = 3
}
