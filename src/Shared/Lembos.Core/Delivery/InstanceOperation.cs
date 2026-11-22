namespace Lembos.Core.Delivery;

/// <summary>Whether work at an instance builds what the instance is of, or takes it away.</summary>
/// <remarks>
/// One type of work with two directions, not a second type for teardown. A destroy uses the same blueprint, state key
/// and plan to approve as the apply, and a teardown recorded any other way would be missing from the build history.
/// </remarks>
public enum InstanceOperation
{
    Apply = 1,

    /// <summary>Take away what an earlier apply made, from the same state.</summary>
    Destroy = 2
}
