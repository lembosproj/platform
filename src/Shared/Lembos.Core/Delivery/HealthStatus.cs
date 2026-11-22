namespace Lembos.Core.Delivery;

/// <summary>
/// How something behaves, as last probed. Both instance types share it: a workload and the environment it runs in are
/// healthy or not in the same sense.
/// </summary>
/// <remarks>
/// Separate from any lifecycle, and excluded from drift. Health changes on its own schedule, so an instance whose pins
/// match the desired ones can still be unhealthy, and treating that as drift would redeploy something already correct.
/// </remarks>
public enum HealthStatus
{
    /// <summary>Nothing has reported yet.</summary>
    Unknown = 0,
    Healthy = 1,
    Degraded = 2,
    Unhealthy = 3
}
