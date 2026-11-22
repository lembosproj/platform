namespace Lembos.Core.Delivery;

/// <summary>
/// Whether an instance exists. It does not say whether work may land on it: for a slot, that is the slot's state on the
/// environment version, a placement decision the instance cannot see.
/// </summary>
public enum InstanceLifecycle
{
    /// <summary>Intent recorded, nothing built yet.</summary>
    Pending = 1,

    /// <summary>Something is built here.</summary>
    Live = 2,

    Terminating = 3,

    /// <summary>Removed. Kept as a record rather than deleted, so history stays readable.</summary>
    Terminated = 4
}
