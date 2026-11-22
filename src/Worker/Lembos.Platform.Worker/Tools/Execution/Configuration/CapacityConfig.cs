using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Tools.Execution.Configuration;

/// <summary>
/// What this worker measures before it admits another tool step (ADR012).
/// </summary>
/// <remarks>
/// A count alone — <see cref="WorkspaceConfig.MaxConcurrentSteps"/> — knows nothing about what a step costs. Four
/// steps on a pod with two gigabytes behave differently from four on a pod with eight. A step that fills the
/// workspace volume makes every step beside it fail. These targets make admission a decision about the container
/// rather than about the number. The count stays as the ceiling.
/// <para>
/// The worker measures against the container's cgroup where there is one, so the tool processes that a step starts
/// are counted. On a developer's machine the worker uses the process's own figures instead, and they undercount the
/// tool processes.
/// </para>
/// </remarks>
public sealed class CapacityConfig : IValidatableConfig
{
    public const string SectionName = "Tools:Capacity";

    /// <summary>Admit while the container's CPU use, as a fraction of its quota, is below this.</summary>
    public double TargetCpuUsage { get; set; } = 0.8;

    /// <summary>Admit while the container's memory use, as a fraction of its limit, is below this.</summary>
    /// <remarks>
    /// Memory is the resource that kills a pod. A provider uses several hundred megabytes of resident memory. A pod
    /// that goes over its limit is ended in the middle of an apply, with a state lock held. The margin is for what a
    /// step admitted a moment ago has not used yet.
    /// </remarks>
    public double TargetMemoryUsage { get; set; } = 0.8;

    /// <summary>Never admit a step that would take the workspace volume below this.</summary>
    public int MinimumFreeDiskMegabytes { get; set; } = 1024;

    /// <summary>
    /// What a step in flight may still write, counted against the free space before admitting another.
    /// </summary>
    /// <remarks>
    /// A checkout, a rendered root and a plan file. The providers themselves are linked from the shared cache rather
    /// than copied, and the cache grows per provider version, not per step.
    /// </remarks>
    public int ReservedDiskPerStepMegabytes { get; set; } = 512;

    /// <summary>
    /// How long to wait after an admission before measuring again.
    /// </summary>
    /// <remarks>
    /// A step admitted a moment ago has not started its tool yet. A measurement taken at once would not include it,
    /// so it would admit the next step, and the next, up to the ceiling. Admission would then be the bare count,
    /// which the targets exist to improve on.
    /// </remarks>
    public TimeSpan RampDelay { get; set; } = TimeSpan.FromSeconds(2);

    public long MinimumFreeDiskBytes => MinimumFreeDiskMegabytes * 1024L * 1024L;

    public long ReservedDiskPerStepBytes => ReservedDiskPerStepMegabytes * 1024L * 1024L;

    public IEnumerable<string> Validate()
    {
        foreach (var (name, value) in new[] { (nameof(TargetCpuUsage), TargetCpuUsage), (nameof(TargetMemoryUsage), TargetMemoryUsage) })
        {
            if (value is <= 0 or > 1 || double.IsNaN(value))
            {
                yield return
                    $"{SectionName}:{name} is {value}. It is the fraction of the container's quota to stay "
                    + "under, so it is above 0 and at most 1.";
            }
        }

        if (MinimumFreeDiskMegabytes < 0)
            yield return $"{SectionName}:{nameof(MinimumFreeDiskMegabytes)} is negative; give 0 or more.";

        if (ReservedDiskPerStepMegabytes < 0)
            yield return $"{SectionName}:{nameof(ReservedDiskPerStepMegabytes)} is negative; give 0 or more.";

        if (RampDelay < TimeSpan.Zero)
            yield return $"{SectionName}:{nameof(RampDelay)} is negative; give a duration, or 0 to measure at once.";
    }
}
