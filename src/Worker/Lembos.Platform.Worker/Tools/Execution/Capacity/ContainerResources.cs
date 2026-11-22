using System.Diagnostics;
using System.Globalization;

namespace Lembos.Platform.Worker.Tools.Execution.Capacity;

/// <summary>
/// The container's CPU, memory and workspace disk, read the way the kernel accounts for them.
/// </summary>
/// <remarks>
/// <b>The cgroup, not the process.</b> A tool step is a terraform or helm process that this worker starts, and the
/// worker's own figures would not include it. The container's cgroup counts every process in the pod, and its limits
/// are the pod's resource limits. The probe reads cgroup v2 first, and v1 where a node still runs it. Where neither
/// exists, as on a developer's machine, the probe uses the process's own working set and processor time instead.
/// That undercounts the tools, and <c>CapacityConfig</c> says so.
/// <para>
/// CPU is a rate, so it needs two readings. Usage is the CPU time used between the previous sample and this one,
/// divided by the wall time between them and by the cores the quota allows. Samples closer together than a quarter
/// of a second reuse the last rate rather than divide two tiny numbers.
/// </para>
/// </remarks>
internal sealed class ContainerResources(string workspaceDirectory, TimeProvider clock) : IResourceProbe
{
    private const string CgroupRoot = "/sys/fs/cgroup";

    private static readonly TimeSpan MinimumInterval = TimeSpan.FromMilliseconds(250);

    private readonly Lock _gate = new();
    private DateTimeOffset _sampledAt;
    private double _cpuSeconds;
    private double _cpuUsage;

    public ResourceSample Sample()
    {
        lock (_gate)
        {
            var now = clock.GetUtcNow();
            var cpuSeconds = CpuSeconds();

            if (_sampledAt == default)
            {
                _sampledAt = now;
                _cpuSeconds = cpuSeconds;
            }
            else if (now - _sampledAt >= MinimumInterval)
            {
                var wall = (now - _sampledAt).TotalSeconds;
                _cpuUsage = Math.Clamp((cpuSeconds - _cpuSeconds) / (wall * Cpus()), 0, 1);
                _sampledAt = now;
                _cpuSeconds = cpuSeconds;
            }

            return new ResourceSample(_cpuUsage, MemoryUsage(), FreeDiskBytes());
        }
    }

    // ── Memory ──

    private static double MemoryUsage()
    {
        var limit = MemoryLimitBytes();
        var used = MemoryUsedBytes();

        return limit is > 0 ? Math.Clamp((double)used / limit.Value, 0, 1) : 0;
    }

    private static long MemoryUsedBytes()
    {
        if (ParseBytes(Read($"{CgroupRoot}/memory.current")) is { } v2)
            return v2;
        if (ParseBytes(Read($"{CgroupRoot}/memory/memory.usage_in_bytes")) is { } v1)
            return v1;

        return Process.GetCurrentProcess().WorkingSet64;
    }

    private static long? MemoryLimitBytes()
    {
        var limit = ParseMemoryLimit(Read($"{CgroupRoot}/memory.max"))
            ?? ParseMemoryLimit(Read($"{CgroupRoot}/memory/memory.limit_in_bytes"));

        return limit ?? GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
    }

    /// <summary>A cgroup memory limit, or null where the file says there is none.</summary>
    /// <remarks>
    /// v2 writes <c>max</c>. v1 writes a number near the largest value a signed 64-bit integer holds, rounded to a
    /// page. Anything in the top quarter of that range is read as unlimited.
    /// </remarks>
    internal static long? ParseMemoryLimit(string? content)
    {
        if (content is null || ParseBytes(content) is not { } bytes)
            return null;

        return bytes >= long.MaxValue / 4 ? null : bytes;
    }

    // ── CPU ──

    private static double CpuSeconds()
    {
        if (Read($"{CgroupRoot}/cpu.stat") is { } stat && ParseCpuStatUsageMicroseconds(stat) is { } usec)
            return usec / 1_000_000d;
        if (ParseBytes(Read($"{CgroupRoot}/cpu,cpuacct/cpuacct.usage")) is { } nanos)
            return nanos / 1_000_000_000d;

        return Process.GetCurrentProcess().TotalProcessorTime.TotalSeconds;
    }

    private static double Cpus()
    {
        if (Read($"{CgroupRoot}/cpu.max") is { } max && ParseCpuMax(max) is { } v2)
            return v2;

        var quota = ParseBytes(Read($"{CgroupRoot}/cpu,cpuacct/cpu.cfs_quota_us"));
        var period = ParseBytes(Read($"{CgroupRoot}/cpu,cpuacct/cpu.cfs_period_us"));

        if (quota is > 0 && period is > 0)
            return (double)quota.Value / period.Value;

        return Environment.ProcessorCount;
    }

    /// <summary>
    /// The cores that a cgroup v2 <c>cpu.max</c> allows — <c>200000 100000</c> is two — or null for <c>max</c>.
    /// </summary>
    internal static double? ParseCpuMax(string content)
    {
        var parts = content.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (parts.Length != 2 || parts[0] == "max")
            return null;

        return long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var quota)
            && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var period)
            && quota > 0 && period > 0
                ? (double)quota / period
                : null;
    }

    /// <summary>The <c>usage_usec</c> line of a cgroup v2 <c>cpu.stat</c>.</summary>
    internal static long? ParseCpuStatUsageMicroseconds(string content)
    {
        foreach (var line in content.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (parts.Length == 2 && parts[0] == "usage_usec"
                && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var usec))
            {
                return usec;
            }
        }

        return null;
    }

    // ── Disk ──

    private long? FreeDiskBytes()
    {
        try
        {
            System.IO.Directory.CreateDirectory(workspaceDirectory);
            return new DriveInfo(workspaceDirectory).AvailableFreeSpace;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Unknown rather than zero: a volume that cannot be asked must not hold every step back for ever.
            return null;
        }
    }

    private static long? ParseBytes(string? content) =>
        content is not null
        && long.TryParse(content.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    private static string? Read(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
