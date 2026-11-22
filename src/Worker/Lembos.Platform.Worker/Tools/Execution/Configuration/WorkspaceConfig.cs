using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Tools.Execution.Configuration;

/// <summary>
/// Where a tool step does its work on disk, and how many steps may use it at once.
/// </summary>
/// <remarks>
/// Three directories rather than one, because they have three different lifetimes and only one of them is per step.
/// A step's workspace is built and deleted inside a single activity. The toolchain and the provider cache are shared
/// by every step this worker serves. They are the reason a plan takes seconds of work rather than a download.
/// <para>
/// <b>These three assume one process per set.</b> A worker instance is a container with its own filesystem. So the
/// caches have exactly one writer, and the in-process gates that guard them are enough. Throughput comes from
/// <see cref="MaxConcurrentSteps"/>: several steps inside one process. It does not come from several processes behind
/// one directory, which would turn a shared cache into a race that nobody configured.
/// </para>
/// <para>
/// Settings rather than the temp directory they default to, because the default is wrong in exactly the places where
/// it matters. A container's <c>/tmp</c> is usually small and always ephemeral. A fleet pointed at it fetches a
/// provider of several hundred megabytes again after each pod restart, and can fill its own filesystem in the middle
/// of an apply. What a deployment wants is a volume, and these settings let it say so.
/// </para>
/// </remarks>
public sealed class WorkspaceConfig : IValidatableConfig
{
    public const string SectionName = "Tools:Workspace";

    /// <summary>
    /// Where each step's workspace is built: the fetched module, the generated root, and the saved plan.
    /// </summary>
    /// <remarks>
    /// One directory per provisioning, deleted and rebuilt at the start of every attempt. So it holds nothing worth
    /// keeping, but it needs space: a plan file and a module checkout per step in flight.
    /// </remarks>
    public string WorkDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "lembos-work");

    /// <summary>The terraform, tofu and helm binaries this worker has fetched, by version.</summary>
    /// <remarks>
    /// Worth a volume on its own. A blueprint pins its version, so a fleet that serves several pins holds several
    /// binaries. Losing them costs a download on the next step that takes each one.
    /// </remarks>
    public string ToolchainDirectory { get; set; } = Path.Combine(Path.GetTempPath(), "lembos-toolchain");

    /// <summary>
    /// The shared provider cache — <c>TF_PLUGIN_CACHE_DIR</c>.
    /// </summary>
    /// <remarks>
    /// By far the largest of the three, and the one whose loss is felt most. The AWS provider alone is several
    /// hundred megabytes, and without this cache every step downloads it again.
    /// <para>
    /// Only one init writes to it at a time. That still holds if two workers point at one directory, because the
    /// lock is a file in this directory, not anything in process. But two workers on <em>different</em> hosts must
    /// not share it over a network filesystem, where the lock is only as reliable as that filesystem's locking.
    /// </para>
    /// </remarks>
    public string PluginCacheDirectory { get; set; } =
        Path.Combine(Path.GetTempPath(), "lembos-terraform-plugins");

    /// <summary>The most tool steps this worker will execute at once.</summary>
    /// <remarks>
    /// The ceiling. Below it, <see cref="CapacityConfig"/> decides from what the container is using whether another
    /// step is admitted. So this is the limit a pod does not go past, not what it always runs. A pod can go past it
    /// by one at most, when both execution queues' open polls bring back a task at the same time
    /// (<see cref="Execution.Capacity.ToolSlotSupplier"/>).
    /// <para>
    /// <b>Why a bound.</b> Without one, a process would start as many terraform steps as the queue handed it. Each of
    /// those is a terraform plus its providers, several hundred megabytes each, against somebody else's rate-limited
    /// API. The result is not a clean failure. The host swaps, the slowest step misses its heartbeat, and the
    /// cancellation kills a terraform that was holding a state lock.
    /// </para>
    /// <para>
    /// Four rather than one, because a step is mostly waiting. A cluster takes minutes to appear, and the worker is
    /// idle for nearly all of that time. Four also makes a single worker process the right shape for a fleet:
    /// parallel steps inside one process, where the caches have one writer, instead of several processes that share
    /// directories none of them owns.
    /// </para>
    /// </remarks>
    public int MaxConcurrentSteps { get; set; } = 4;

    /// <summary>
    /// How long a cached provider version or tool version is kept after a step last used it.
    /// </summary>
    /// <remarks>
    /// The two caches are the only thing on a worker's volume that keeps growing. Every provider and every pinned
    /// tool that a blueprint ever named stays until something removes it. What nothing has asked for in this long is
    /// removed. The next step that wants it fetches it again, which costs a download, not a failure.
    /// </remarks>
    public TimeSpan CacheRetention { get; set; } = TimeSpan.FromDays(30);

    /// <summary>
    /// How long a tool interrupted by a cancel is given to stop before it is killed (ADR012).
    /// </summary>
    /// <remarks>
    /// <b>Minutes, not seconds.</b> An interrupted terraform finishes the operations it has in flight before it
    /// writes its state and releases its lock. A cluster or a database half-way through being created is exactly such
    /// an operation. A tool killed sooner leaves the state lock held and the state behind what was actually built.
    /// Those are the two things a cancel must not cost. The activity heartbeats the whole time, so waiting does not
    /// time it out.
    /// <para>
    /// The period is never unbounded, on purpose: a tool that ignores the interrupt must not hold the activity open
    /// for ever. A kill after this period is reported as a failure, because what the tool left behind is no longer
    /// known.
    /// </para>
    /// </remarks>
    public TimeSpan CancellationGracePeriod { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Rejects paths that would resolve somewhere nobody chose.
    /// </summary>
    /// <remarks>
    /// Relative paths are refused rather than resolved. They would resolve against the process's working directory,
    /// which for this worker is wherever it was started from. So the same setting would mean one directory under the
    /// app host and another in a container. A step could then fill a repository checkout with provider binaries, in a
    /// place that nobody configured.
    /// </remarks>
    public IEnumerable<string> Validate()
    {
        foreach (var (name, value) in Directories())
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                yield return $"{SectionName}:{name} is empty. Remove it to take the default, or give a path.";
                continue;
            }

            if (!Path.IsPathFullyQualified(value))
            {
                yield return
                    $"{SectionName}:{name} is '{value}', which is relative. It would resolve against "
                    + "whichever directory this worker was started from; give an absolute path.";
            }
        }

        if (MaxConcurrentSteps < 1)
        {
            yield return
                $"{SectionName}:{nameof(MaxConcurrentSteps)} is {MaxConcurrentSteps}. A worker that may execute "
                + "none serves its queue by holding every step in it; give at least 1.";
        }

        if (CacheRetention <= TimeSpan.Zero)
        {
            yield return
                $"{SectionName}:{nameof(CacheRetention)} is {CacheRetention}. A cache kept for no time is "
                + "re-downloaded on every step; give it days.";
        }

        if (CancellationGracePeriod <= TimeSpan.Zero)
        {
            yield return
                $"{SectionName}:{nameof(CancellationGracePeriod)} is {CancellationGracePeriod}. A tool given no "
                + "time to stop is killed on every cancel, which leaves terraform's state lock held; give it "
                + "minutes.";
        }

        // Sharing one directory between two of these is not a partial mistake: the work directory is deleted
        // per attempt, so pointing the toolchain or the provider cache at it means a step in flight erases
        // what another step is executing out of.
        foreach (var duplicate in Directories()
                     .GroupBy(entry => entry.Value, StringComparer.Ordinal)
                     .Where(group => group.Count() > 1))
        {
            yield return
                $"{SectionName}: {string.Join(" and ", duplicate.Select(entry => entry.Name))} are both "
                + $"'{duplicate.Key}'. These need separate directories — the work directory is deleted at "
                + "the start of every attempt, which would take the others with it.";
        }
    }

    private (string Name, string Value)[] Directories() =>
    [
        (nameof(WorkDirectory), WorkDirectory),
        (nameof(ToolchainDirectory), ToolchainDirectory),
        (nameof(PluginCacheDirectory), PluginCacheDirectory)
    ];
}
