using System.Diagnostics;
using System.Text.RegularExpressions;
using Lembos.Platform.Worker.Tools.Execution;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>What a terraform invocation did.</summary>
/// <param name="ExitCode">
/// Kept rather than reduced to a boolean because <c>plan -detailed-exitcode</c> uses 2 to mean "changes
/// pending", which is a success and the whole reason for planning.
/// </param>
public sealed record TerraformResult(int ExitCode, string Output, string Error)
{
    /// <summary>Whether the command did what it was asked. 2 is a plan with changes, not a failure.</summary>
    public bool Succeeded => ExitCode is 0 or 2;

    /// <summary>Whether a plan found anything to do.</summary>
    public bool HasChanges => ExitCode == 2;

    /// <summary>
    /// Both streams, in the order a reader wants them: what happened, then what went wrong.
    /// </summary>
    /// <remarks>
    /// Terraform writes progress to stdout and diagnostics to stderr, so a step recording only one of
    /// them leaves either the work or the reason it failed unexplained.
    /// </remarks>
    public string Transcript =>
        string.IsNullOrWhiteSpace(Error) ? Output : $"{Output}\n{Error}".TrimStart();
}

/// <summary>
/// Runs the module tool's binary that a blueprint version pins: <c>terraform</c> or <c>tofu</c>. Both take the same
/// commands, flags and <c>TF_*</c> variables.
/// </summary>
/// <remarks>
/// A child process rather than a library, because neither tool has a supported one. <c>BlueprintTool.Version</c>
/// decides which binary runs, so two blueprints pinned to different versions get the versions they pinned, rather than
/// whichever the worker image happens to carry.
/// <para>
/// <b><c>-no-color</c> is passed only to the commands whose output is parsed.</b> Terraform writes its SGR escapes to a
/// pipe as readily as to a terminal. Being redirected does not suppress them; only that flag does. So leaving it off
/// means the transcript a reader watches carries the colours the tool chose, rather than colours this codebase guessed
/// at by matching line prefixes. <c>show -json</c> and <c>output -json</c> keep the flag, because their output is a
/// document that something deserialises.
/// </para>
/// </remarks>
/// <param name="gracePeriod">
/// How long an interrupted terraform is given to finish the work it has in progress, write its state and release its
/// lock, before it is killed. Minutes rather than seconds, because a half-created resource is exactly what it is
/// finishing.
/// </param>
internal sealed class TerraformCli(
    string executablePath,
    string pluginCacheDirectory,
    TimeSpan gracePeriod,
    ILogger<TerraformCli> logger)
{
    /// <summary>
    /// The binary's name, as a failure names the command that failed: <c>terraform</c> or <c>tofu</c>.
    /// </summary>
    public string Name { get; } = Path.GetFileNameWithoutExtension(executablePath);

    /// <remarks>
    /// <b>Serialised across the whole host, because the plugin cache is not safe to write concurrently.</b> Terraform
    /// documents <c>TF_PLUGIN_CACHE_DIR</c> as single-writer. Two inits resolving the same provider both unpack into
    /// the same path, and the loser links a binary that the winner is still writing. That does not produce an obvious
    /// file error. It produces a provider that fails its handshake, or one whose digest no longer matches the lock file
    /// written a moment earlier. That is how a plan with nothing wrong with it fails in three different ways, depending
    /// on who lost the race.
    /// <para>
    /// A lock file rather than a <c>SemaphoreSlim</c>, because every worker pointed at the same directory shares the
    /// cache. An in-process gate would hold for only one of them.
    /// </para>
    /// <para>
    /// It guards init against init. That is enough only because init does not rewrite an entry it finds intact. A plan
    /// reads the cache without taking this lock, so the fix has three parts. The lock stops concurrent writers. Leaving
    /// out <c>-upgrade</c> stops init from resolving again what is cached. And
    /// <c>TF_PLUGIN_CACHE_MAY_BREAK_DEPENDENCY_LOCK_FILE</c> (see <see cref="RunAsync"/>) stops init from fetching a
    /// provider the cache already holds. Without that setting, and with no lock file in the workspace, init fetches the
    /// provider every time, and writes the copy over the cached one while another step is executing it.
    /// </para>
    /// </remarks>
    public async Task<TerraformResult> InitAsync(
        string directory,
        IReadOnlyList<string> backendConfig,
        IReadOnlyDictionary<string, string> environment,
        Action<string>? onLine = null,
        CancellationToken ct = default)
    {
        // No -upgrade. Every step inits a directory this worker has just written from scratch, so there is
        // no prior selection to upgrade from — and the flag is not free: it makes init re-resolve and
        // rewrite the shared cache entry on every step, including one another step's plan is at that moment
        // executing out of. Replacing a provider binary under a live plugin process kills it, and what
        // Terraform reports is "Plugin did not respond", which reads like a provider fault rather than
        // something the platform did to itself. Without it, an init whose provider is already cached links
        // what is there and touches nothing.
        var arguments = new List<string> { "init", "-input=false" };
        arguments.AddRange(backendConfig.Select(entry => $"-backend-config={entry}"));

        using var _ = await PluginCacheLock.AcquireAsync(pluginCacheDirectory, logger, ct);

        return await RunAsync(directory, arguments, environment, onLine, ct);
    }

    /// <summary>
    /// Plans, and writes the plan to a file so what gets applied is what was reviewed.
    /// </summary>
    /// <remarks>
    /// Applying a saved plan rather than re-planning at apply time is what makes an approval mean
    /// something: without it, the world could change between the plan a human agreed to and the changes
    /// the apply actually makes.
    /// </remarks>
    public Task<TerraformResult> PlanAsync(
        string directory,
        string planFile,
        IReadOnlyDictionary<string, string> environment,
        bool destroy = false,
        Action<string>? onLine = null,
        CancellationToken ct = default,
        bool refreshOnly = false,
        IReadOnlyList<string>? replace = null) =>
        RunAsync(directory, PlanArguments(planFile, destroy, refreshOnly, replace ?? []), environment, onLine, ct);

    internal static List<string> PlanArguments(string planFile, bool destroy, bool refreshOnly, IReadOnlyList<string> replace)
    {
        var arguments = new List<string>
        {
            "plan", "-input=false", "-detailed-exitcode", $"-out={planFile}"
        };

        if (destroy)
            arguments.Add("-destroy");

        // Destroyed and made again, though nothing in the configuration changed: an adopted resource a failed create may
        // have left broken (ADR012). Terraform imports and replaces it in the same plan.
        foreach (var address in replace)
            arguments.Add($"-replace={address}");

        // Only what changed outside Terraform since its last apply: nothing is proposed to put it back.
        if (refreshOnly)
            arguments.Add("-refresh-only");

        return arguments;
    }

    /// <summary>Renders a saved plan as JSON, which is what gets recorded against the step.</summary>
    /// <remarks>
    /// Deliberately unstreamed. This is one machine-readable document rather than progress, and a reader
    /// watching an apply has no use for its lines arriving one at a time.
    /// </remarks>
    public Task<TerraformResult> ShowPlanAsync(
        string directory,
        string planFile,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken ct = default) =>
        RunAsync(directory, ["show", "-json", "-no-color", planFile], environment, null, ct);

    /// <summary>Applies a saved plan, saying what happened to each resource as it goes.</summary>
    /// <remarks>
    /// <b>With <c>-json</c>.</b> Terraform reports each resource it starts, finishes or fails as an event. The returned
    /// log reads these events for the step's report (ADR012). Each event also carries the line a person would have
    /// read. That line is what <paramref name="onLine"/> is given and what the result's output holds. This costs the
    /// colours of the human-readable output. The plan's log keeps them.
    /// </remarks>
    public async Task<(TerraformResult Result, TerraformApplyLog Log)> ApplyAsync(
        string directory,
        string planFile,
        IReadOnlyDictionary<string, string> environment,
        Action<string>? onLine = null,
        CancellationToken ct = default)
    {
        var log = new TerraformApplyLog();
        var result = await RunAsync(
            directory, ["apply", "-input=false", "-auto-approve", "-json", planFile],
            environment, line => onLine?.Invoke(log.Read(line)), ct);

        return (result with { Output = TerraformApplyLog.Readable(result.Output) }, log);
    }

    /// <summary>
    /// The schema of every provider the workspace was opened with, as JSON: what each resource type's attributes are, and
    /// which of them the provider alone sets.
    /// </summary>
    /// <remarks>Unstreamed: one document, and a long one, read by the worker.</remarks>
    public Task<TerraformResult> ProvidersSchemaAsync(
        string directory,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken ct = default) =>
        RunAsync(directory, ["providers", "schema", "-json"], environment, null, ct);

    /// <summary>Renders the state as JSON: each resource it holds, with its attributes.</summary>
    /// <remarks>Unstreamed, as a plan's rendering is: one document, read by the worker.</remarks>
    public Task<TerraformResult> ShowStateAsync(
        string directory,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken ct = default) =>
        RunAsync(directory, ["show", "-json", "-no-color"], environment, null, ct);

    public Task<TerraformResult> OutputAsync(
        string directory,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken ct = default) =>
        RunAsync(directory, ["output", "-json", "-no-color"], environment, null, ct);

    /// <param name="onLine">
    /// Called with each line as it is produced, on the reader's own thread. It is optional, and null for the commands
    /// whose output is a document rather than progress.
    /// <para>
    /// The transcript is still assembled in full and returned: streaming is an extra reader, not a replacement for the
    /// record. A callback that throws is caught here, because otherwise it would fail the step over a subscriber
    /// problem. A line nobody sees is a smaller failure than an apply that stops.
    /// </para>
    /// </param>
    /// <exception cref="ToolInterruptedException">
    /// The step was cancelled while terraform was running. It was interrupted rather than killed, so it had the
    /// chance to write its state and release its lock — see <see cref="ToolProcess"/>.
    /// </exception>
    private async Task<TerraformResult> RunAsync(
        string directory,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment,
        Action<string>? onLine,
        CancellationToken ct)
    {
        var start = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = directory
        };

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        // Credentials travel as environment variables and never as arguments: an argument list is visible to
        // every other process on the host, and it is what a crash dump and a process listing both show.
        foreach (var (key, value) in environment)
            start.Environment[key] = value;

        // Terraform is chatty on stdout and writes its diagnostics to stderr; both are captured because a
        // step that recorded only one leaves either the work or the failure unexplained.
        start.Environment["TF_IN_AUTOMATION"] = "1";
        start.Environment["TF_INPUT"] = "0";
        // A plugin cache shared across steps, so a fleet does not re-download every provider per step.
        // Writing to it is serialised by PluginCacheLock; see InitAsync for why that is not optional.
        start.Environment["TF_PLUGIN_CACHE_DIR"] = pluginCacheDirectory;

        // Use what the cache holds. By default Terraform takes a cached provider only when the lock file already
        // records its checksum — and every workspace here is written from scratch, with none — so each init
        // fetched the provider again and wrote it over the cached copy in place, under any step executing it at
        // that moment: the apply failed its handshake, "Failed to read any lines from plugin's stdout". What the
        // setting costs is a lock file valid for this platform only, and this one is thrown away with the step.
        start.Environment["TF_PLUGIN_CACHE_MAY_BREAK_DEPENDENCY_LOCK_FILE"] = "1";

        // On macOS the tool trusts what the system keychain trusts. A newer Go reads SSL_CERT_DIR and SSL_CERT_FILE
        // there too, and takes them for every root it trusts: a developer's app host sets SSL_CERT_DIR to its own
        // certificate, and OpenTofu then refused its registry as signed by an unknown authority. The keychain already
        // trusts that certificate, which is how the tool reaches the Orchestrator's state.
        if (OperatingSystem.IsMacOS())
        {
            start.Environment.Remove("SSL_CERT_DIR");
            start.Environment.Remove("SSL_CERT_FILE");
        }

        logger.LogInformation(
            "{Tool} {Arguments} in {Directory}", Name, string.Join(' ', arguments), directory);

        // A cancel interrupts terraform rather than abandoning it. Abandoned, it kept running with nobody
        // reading it; killed, it never reached the part of its shutdown that releases the state lock — and
        // the next step on that state failed to acquire it, as did every retry after, a destination wedged by
        // a cancellation nobody saw.
        var result = await ToolProcess.RunAsync(start, onLine, gracePeriod, logger, ct);

        return new TerraformResult(result.ExitCode, result.Output, result.Error);
    }
}

/// <summary>
/// The one writer allowed into the shared provider cache at a time.
/// </summary>
/// <remarks>
/// Held across a whole <c>terraform init</c> rather than around the download alone, because the window that matters
/// spans resolution, unpacking and the lock file that init writes from what it found. A second init reading the cache
/// in the middle of the first one's unpack is exactly the case this exists to stop.
/// <para>
/// The wait is unbounded on purpose. An init that queues behind another finishes late. One that gave up waiting would
/// fail a step over contention, which is much worse.
/// </para>
/// </remarks>
internal static class PluginCacheLock
{
    /// <summary>
    /// What a step says when the cached provider it linked is not a working binary.
    /// </summary>
    /// <remarks>
    /// Four spellings of one fault. Terraform reports a broken cache entry differently depending on how
    /// far it got: refusing to exec it, failing the handshake with something it did exec, failing to read
    /// its schema, or noticing the digest no longer matches what the lock file recorded.
    /// </remarks>
    private static readonly string[] CorruptCacheSignatures =
    [
        "exec format error",
        "Failed to load plugin schemas",
        "plugin failed to negotiate the initial go-plugin protocol handshake",
        "does not match any of the checksums recorded in the dependency lock file"
    ];

    /// <summary>Whether a transcript is describing a cache that has to be thrown away.</summary>
    /// <remarks>
    /// Matched against the transcript with its whitespace collapsed, because Terraform wraps its diagnostics at about
    /// eighty columns. So each of these signatures is long enough to be split across two lines by a message that
    /// happened to start further along. Matched literally, the recovery they exist to trigger would run or not,
    /// depending on where in a paragraph the phrase fell.
    /// </remarks>
    public static bool ReportsCorruption(string transcript) =>
        CorruptCacheSignatures.Any(signature =>
            Unwrapped(transcript).Contains(signature, StringComparison.Ordinal));

    /// <summary>One line, so a wrapped diagnostic reads as the sentence it is.</summary>
    private static string Unwrapped(string transcript) =>
        Whitespace.Replace(transcript, " ");

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

    /// <summary>
    /// A provider source address as terraform writes it, such as <c>registry.terraform.io/hashicorp/aws</c>.
    /// </summary>
    /// <remarks>
    /// The host must carry a dot. That keeps this from matching the three-segment filesystem paths that appear in the
    /// same diagnostics.
    /// </remarks>
    private static readonly Regex ProviderAddress = new(
        @"\b[a-z0-9][a-z0-9\-]*(?:\.[a-z0-9][a-z0-9\-]*)+/[\w.\-]+/[\w.\-]+\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// The providers a failing transcript names, as cache-relative paths.
    /// </summary>
    /// <remarks>
    /// Terraform says which provider it could not execute, load or verify: every one of the signatures above appears
    /// beside its source address. So the cache does not have to be emptied to clear one bad entry. The list is empty
    /// when the transcript names none, which the caller reads as "throw away everything".
    /// </remarks>
    public static IReadOnlyList<string> CorruptProviders(string transcript) =>
    [
        .. ProviderAddress.Matches(Unwrapped(transcript))
            .Select(match => match.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
    ];

    /// <summary>
    /// Providers a step found unusable, waiting for a moment when they can safely be thrown away.
    /// </summary>
    /// <remarks>
    /// <b>Recorded now, deleted later, and that is the whole point.</b> Terraform links a provider out of this cache
    /// into every workspace that uses it, and keeps reading it for the length of the plan and the apply. So deleting
    /// one while other steps are going removes the binary while they still use it, and what they report is the same
    /// corruption that triggered the delete. One bad download became four failed steps and three more purges.
    /// </remarks>
    private static readonly HashSet<string> Suspect = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many steps are currently reading this cache.</summary>
    private static int _readers;

    /// <summary>
    /// Closed while a purge is waiting for its moment, so no new step joins the ones it is waiting on.
    /// </summary>
    private static readonly SemaphoreSlim Entry = new(1, 1);

    /// <summary>
    /// How long a purge waits for the steps already going to finish.
    /// </summary>
    /// <remarks>
    /// Bounded, because an apply runs for as long as it runs, and a new step must not wait behind one for an hour to
    /// clear a cache entry it may not even need. A purge that gives up is not lost. The entry stays suspect and the
    /// next step to arrive tries again, and the step that caused the purge is being retried anyway.
    /// </remarks>
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Records that a provider could not be used, to be thrown away when nothing is reading it.</summary>
    public static void MarkSuspect(string transcript)
    {
        var named = CorruptProviders(transcript);

        lock (Suspect)
        {
            // Nothing named. The whole cache is suspect, which the empty set means to the purge below.
            if (named.Count == 0)
                Suspect.Add(Everything);
            else
                foreach (var provider in named)
                    Suspect.Add(provider);
        }
    }

    /// <summary>What a suspect entry is called when the transcript named no provider at all.</summary>
    private const string Everything = "*";

    /// <summary>
    /// Registers a step as a reader of this cache, clearing anything suspect first.
    /// </summary>
    /// <remarks>
    /// The purge happens here rather than where the corruption was found, because this is the one moment when it is
    /// safe: the step that found it has finished and released the cache, and this one has not started. Dispose the
    /// result when the step is done with terraform, not when init ends, because a plan reads the provider it linked for
    /// as long as it runs.
    /// </remarks>
    public static async Task<IDisposable> UseAsync(
        string cacheDirectory, ILogger logger, CancellationToken ct)
    {
        await Entry.WaitAsync(ct);

        try
        {
            await PurgeSuspectAsync(cacheDirectory, logger, ct);
            Interlocked.Increment(ref _readers);
        }
        finally
        {
            Entry.Release();
        }

        return new Reader();
    }

    private sealed class Reader : IDisposable
    {
        public void Dispose() => Interlocked.Decrement(ref _readers);
    }

    /// <summary>
    /// Throws away the cached providers a step could not use, so the next init fetches them again.
    /// </summary>
    /// <remarks>
    /// <b>Because a half-written cache entry outlives the step that was writing it.</b> Terraform manages this
    /// directory itself, so a worker killed in the middle of a download — a restart, a crash — leaves a partial binary
    /// that every later step links and none can execute. That does not produce one failure. Every step fails, in the
    /// same way, until something clears the entry.
    /// <para>
    /// Waits for the steps already going. Deleting a provider under a live plan is safe in theory, because a running
    /// process keeps the inode it opened. It is not safe in practice, because terraform links the binary per workspace
    /// and execs it per phase, so the next phase finds nothing there.
    /// </para>
    /// </remarks>
    private static async Task PurgeSuspectAsync(
        string cacheDirectory, ILogger logger, CancellationToken ct)
    {
        string[] suspect;

        lock (Suspect)
        {
            if (Suspect.Count == 0)
                return;

            suspect = [.. Suspect];
        }

        if (!await DrainedAsync(ct))
        {
            // Left suspect on purpose. The next step to arrive tries again, and the step that provoked
            // this is being retried by Temporal in the meantime.
            logger.LogWarning(
                "The provider cache still has {Readers} step(s) reading it; leaving the unusable "
                + "entries for the next step to clear.",
                Volatile.Read(ref _readers));

            return;
        }

        using var _ = await AcquireAsync(cacheDirectory, logger, ct);

        try
        {
            if (!Directory.Exists(cacheDirectory))
                return;

            foreach (var provider in suspect)
            {
                if (provider == Everything)
                {
                    logger.LogWarning(
                        "The cached providers in {Directory} are unusable and the failure named none of "
                        + "them; emptying it so the next step fetches them again.",
                        cacheDirectory);

                    foreach (var entry in Directory.EnumerateDirectories(cacheDirectory))
                        Directory.Delete(entry, recursive: true);

                    continue;
                }

                // Built segment by segment rather than by joining the address, so a hostile-looking
                // address cannot climb out of the cache directory.
                var path = provider.Split('/').Aggregate(cacheDirectory, Path.Combine);

                if (!Directory.Exists(path))
                    continue;

                logger.LogWarning(
                    "The cached copy of {Provider} is unusable; removing it so the next step fetches it "
                    + "again.",
                    provider);

                Directory.Delete(path, recursive: true);
            }

            lock (Suspect)
                Suspect.Clear();
        }
        catch (Exception failure)
        {
            // Reported rather than thrown: the step about to start may not even need the entry, and one
            // that does will report it unusable again.
            logger.LogWarning(failure, "The provider cache could not be cleared.");
        }
    }

    /// <summary>Waits, up to the drain timeout, for every step reading the cache to finish.</summary>
    private static async Task<bool> DrainedAsync(CancellationToken ct)
    {
        var waitingSince = DateTimeOffset.UtcNow;

        while (Volatile.Read(ref _readers) > 0)
        {
            if (DateTimeOffset.UtcNow - waitingSince > DrainTimeout)
                return false;

            await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
        }

        return true;
    }

    /// <summary>
    /// Removes the provider versions that no step has used for <paramref name="olderThan"/>, and returns the number
    /// removed.
    /// </summary>
    /// <remarks>
    /// Use is the write time of the version directory, which <see cref="TouchLinkedProviders"/> sets when an init links
    /// it. Terraform itself never writes a cached entry again once it is there. The eviction runs like a purge: no new
    /// reader may join, the readers already going are waited for, and the exclusive lock stops an init in another
    /// process from running at the same time as the delete. A worker that is never idle for a minute keeps its cache
    /// until it is idle.
    /// </remarks>
    public static async Task<int> EvictUnusedAsync(
        string cacheDirectory, TimeSpan olderThan, ILogger logger, CancellationToken ct, DateTime? now = null)
    {
        if (!Directory.Exists(cacheDirectory))
            return 0;

        await Entry.WaitAsync(ct);

        try
        {
            if (!await DrainedAsync(ct))
            {
                logger.LogInformation(
                    "The provider cache has {Readers} step(s) reading it; evicting unused providers next time.",
                    Volatile.Read(ref _readers));

                return 0;
            }

            using var _ = await AcquireAsync(cacheDirectory, logger, ct);

            var cutoff = (now ?? DateTime.UtcNow) - olderThan;
            var removed = 0;

            // host/namespace/type/version/platform: the version is the unit, because that is what a lock
            // file pins and what init links as a whole.
            foreach (var host in Directory.EnumerateDirectories(cacheDirectory))
            {
                foreach (var @namespace in Directory.EnumerateDirectories(host))
                {
                    foreach (var type in Directory.EnumerateDirectories(@namespace))
                    {
                        foreach (var version in Directory.EnumerateDirectories(type))
                        {
                            if (Directory.GetLastWriteTimeUtc(version) >= cutoff)
                                continue;

                            logger.LogInformation(
                                "Evicting {Provider}, unused since {LastUse:u}.",
                                Path.GetRelativePath(cacheDirectory, version),
                                Directory.GetLastWriteTimeUtc(version));
                            Directory.Delete(version, recursive: true);
                            removed++;
                        }

                        RemoveIfEmpty(type);
                    }

                    RemoveIfEmpty(@namespace);
                }

                RemoveIfEmpty(host);
            }

            return removed;
        }
        finally
        {
            Entry.Release();
        }
    }

    /// <summary>
    /// Marks the cached providers a workspace links as used now, so the sweeper keeps them.
    /// </summary>
    /// <remarks>
    /// Terraform links <c>.terraform/providers/host/namespace/type/version/platform</c> to the cache when the two share
    /// a filesystem (the chart's volume holds both), and copies the provider otherwise. A copy leaves nothing to touch.
    /// So on a split layout an entry in daily use still ages out and is fetched again, which costs a download rather
    /// than causing a failure.
    /// </remarks>
    public static int TouchLinkedProviders(
        string workspaceDirectory, string cacheDirectory, ILogger logger, DateTime? now = null)
    {
        var providers = Path.Combine(workspaceDirectory, ".terraform", "providers");

        if (!Directory.Exists(providers))
            return 0;

        var cacheRoot = Path.GetFullPath(cacheDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var touched = 0;

        foreach (var link in Links(new DirectoryInfo(providers)))
        {
            var target = Path.GetFullPath(Path.Combine(link.Parent!.FullName, link.LinkTarget!));

            if (!target.StartsWith(cacheRoot, StringComparison.Ordinal))
                continue;

            try
            {
                // The platform directory is the link; its parent is the version, which is what eviction reads.
                Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(target)!, now ?? DateTime.UtcNow);
                touched++;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(failure, "Could not mark {Provider} as used.", target);
            }
        }

        return touched;
    }

    /// <summary>Every symbolic link under a directory, without following any.</summary>
    private static IEnumerable<DirectoryInfo> Links(DirectoryInfo directory)
    {
        foreach (var child in directory.EnumerateDirectories())
        {
            if (child.LinkTarget is not null)
            {
                yield return child;
            }
            else
            {
                foreach (var link in Links(child))
                    yield return link;
            }
        }
    }

    private static void RemoveIfEmpty(string directory)
    {
        if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            Directory.Delete(directory);
    }

    /// <summary>Waits for exclusive use of <paramref name="cacheDirectory"/>. Dispose to release it.</summary>
    /// <remarks>
    /// The lock file sits beside the cache rather than inside it, so it is never mistaken for a provider
    /// package by anything walking the directory — Terraform included.
    /// </remarks>
    public static async Task<IDisposable> AcquireAsync(
        string cacheDirectory, ILogger logger, CancellationToken ct)
    {
        Directory.CreateDirectory(cacheDirectory);

        var lockPath = cacheDirectory.TrimEnd(Path.DirectorySeparatorChar) + ".lock";

        var waited = false;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                // FileShare.None is the lock: the second opener gets IOException until the first closes.
                var handle = new FileStream(
                    lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

                if (waited)
                    logger.LogInformation("The provider cache is free; continuing with init.");

                return handle;
            }
            catch (IOException)
            {
                if (!waited)
                {
                    logger.LogInformation(
                        "Another init is writing the provider cache; waiting for it to finish.");
                    waited = true;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), ct);
            }
        }
    }
}
