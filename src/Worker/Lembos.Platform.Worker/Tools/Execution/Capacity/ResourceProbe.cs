namespace Lembos.Platform.Worker.Tools.Execution.Capacity;

/// <summary>
/// What the worker's container is using, at the moment of asking.
/// </summary>
/// <param name="CpuUsage">CPU time over wall time, as a fraction of the container's quota: 0 idle, 1 saturated.</param>
/// <param name="MemoryUsage">Resident memory as a fraction of the container's limit.</param>
/// <param name="FreeDiskBytes">
/// Free space on the volume that holds the work directory. Null when it could not be read.
/// </param>
internal sealed record ResourceSample(double CpuUsage, double MemoryUsage, long? FreeDiskBytes);

/// <summary>Where a <see cref="ResourceSample"/> comes from — the container, or a test.</summary>
internal interface IResourceProbe
{
    ResourceSample Sample();
}
