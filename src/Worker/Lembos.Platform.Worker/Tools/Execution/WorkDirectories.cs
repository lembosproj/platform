namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// The working directory of an instance step group's tool work on this worker: made fresh when a pass opens it, removed
/// when the pass ends.
/// </summary>
/// <remarks>
/// <b>Removed, not kept for a later pass.</b> It holds what the work needs only while it runs: the fetched module or
/// chart, the values it was given, a plan file that can carry sensitive values, and for Helm a kubeconfig that holds
/// the session's credential. No later pass reads it. Each pass builds its own, because the next one may run on another
/// worker days later. If the directories were kept, a worker's disk would collect every pass's checkouts and secrets.
/// <para>
/// <b>Swept for what a crash left.</b> A worker that dies in the middle of a pass cannot remove its own directory. So
/// each pass that opens a directory first removes any that other passes left more than <see cref="Abandoned"/> ago.
/// That is well past the hour that a tool activity may run (see <c>InstanceStepGroupActivityOptions</c>), so nothing
/// that old is still in use, here or on another worker that shares the volume.
/// </para>
/// </remarks>
internal static class WorkDirectories
{
    /// <summary>
    /// Well past a tool activity's one-hour limit, so a directory this old belongs to no running pass.
    /// </summary>
    internal static readonly TimeSpan Abandoned = TimeSpan.FromHours(3);

    public static string Open(string workDirectory, Guid workId, ILogger logger)
    {
        Sweep(workDirectory, Abandoned, logger);

        var root = PathOf(workDirectory, workId);

        // Rebuilt from scratch: a directory left by a previous attempt could hold a stale plan or a half-written
        // values file, and the failure that produces is unreadable.
        if (System.IO.Directory.Exists(root))
            System.IO.Directory.Delete(root, recursive: true);

        System.IO.Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>Removes a pass's directory. A failure is logged, never thrown over the pass's own outcome.</summary>
    public static void Remove(string workDirectory, Guid workId, ILogger logger) =>
        Delete(PathOf(workDirectory, workId), logger);

    /// <summary>
    /// Removes every directory under <paramref name="parent"/> that was last written longer ago than
    /// <paramref name="olderThan"/>.
    /// </summary>
    internal static void Sweep(string parent, TimeSpan olderThan, ILogger? logger, DateTime? now = null)
    {
        if (!System.IO.Directory.Exists(parent))
            return;

        var cutoff = (now ?? DateTime.UtcNow) - olderThan;

        foreach (var directory in System.IO.Directory.EnumerateDirectories(parent))
        {
            if (System.IO.Directory.GetLastWriteTimeUtc(directory) < cutoff)
                Delete(directory, logger);
        }
    }

    /// <remarks>
    /// Terraform links providers out of the shared plugin cache into a workspace. A recursive delete removes the links,
    /// never what they point at.
    /// </remarks>
    private static void Delete(string directory, ILogger? logger)
    {
        try
        {
            if (System.IO.Directory.Exists(directory))
                System.IO.Directory.Delete(directory, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A file still held by a process that has not yet exited. The next sweep takes it.
            logger?.LogWarning(error, "Could not remove {Directory}; the next sweep will.", directory);
        }
    }

    private static string PathOf(string workDirectory, Guid workId) => Path.Combine(workDirectory, workId.ToString("N"));
}
