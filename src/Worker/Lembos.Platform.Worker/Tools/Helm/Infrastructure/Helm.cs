using System.Diagnostics;
using Lembos.Platform.Worker.Tools.Execution;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// What one helm command did.
/// </summary>
/// <param name="ExitCode">
/// Zero is success. Unlike terraform, helm has no second success code — there is no "changes pending"
/// exit, because a rollout does not plan.
/// </param>
/// <param name="Output">Standard output, which for a render or a manifest read is the document itself.</param>
public sealed record HelmResult(int ExitCode, string Output, string Error)
{
    public bool Succeeded => ExitCode == 0;

    /// <summary>
    /// Both streams, in the order a reader wants them: what it did, then what went wrong.
    /// </summary>
    /// <remarks>
    /// They are kept together for the same reason as in the terraform transcript: a step that recorded only one of
    /// them leaves either the work or the failure unexplained.
    /// </remarks>
    public string Transcript => string.IsNullOrWhiteSpace(Error) ? Output : $"{Output}\n{Error}";
}

/// <summary>
/// The helm binary, run against one release.
/// </summary>
/// <remarks>
/// <b>No shared cache, and that is the difference from <c>TerraformCli</c>.</b> Terraform's providers are
/// hundreds of megabytes and are cached across steps, which is why that wrapper carries a cross-process
/// lock and a great deal of care about who writes to the cache. A chart is a tarball of templates. Every
/// step fetches its own, and there is nothing shared to corrupt.
/// <para>
/// Credentials travel in the environment, never in the argument list — an argument list is visible in a
/// process listing and in a crash dump.
/// </para>
/// <para>
/// <b>One way of applying, whichever helm a blueprint pins</b> (ADR012). Helm 4 applies server-side by default. A
/// field that another manager owns — a replica count that an autoscaler or <c>kubectl scale</c> set — then fails the
/// upgrade and the rollback after it. That leaves the release failed for every later rollout and for recovery. Helm 3
/// merges over that field as the chart says. Every upgrade and rollback here asks helm 4 to do the same, so moving a
/// blueprint between the two versions changes nothing about how its objects are applied.
/// </para>
/// </remarks>
/// <param name="gracePeriod">How long an interrupted helm is given to stop before it is killed.</param>
/// <param name="postRender">
/// The flags that tell every render and install to stamp its objects with an instance's marks
/// (<see cref="PostRenderFlagsFor"/>). Null renders the chart as it is.
/// </param>
internal sealed class HelmCli(
    string executablePath,
    string version,
    TimeSpan gracePeriod,
    ILogger<HelmCli> logger,
    IReadOnlyList<string>? postRender = null)
{
    /// <summary>
    /// The manifest this chart and these values would install.
    /// </summary>
    /// <remarks>
    /// <c>helm template</c> rather than <c>upgrade --dry-run</c>, deliberately: the dry run talks to the
    /// cluster and fails when the release does not exist yet, so a first install could not be previewed at
    /// all. Rendering is local and answers the same question — what would be installed — for a release
    /// that exists and one that does not.
    /// </remarks>
    public Task<HelmResult> TemplateAsync(
        string directory,
        string release,
        string chartPath,
        string @namespace,
        string valuesFile,
        IReadOnlyDictionary<string, string> environment,
        Action<string>? onLine = null,
        CancellationToken ct = default) =>
        RunAsync(
            directory,
            ["template", release, chartPath, "--namespace", @namespace, "--values", valuesFile, .. PostRender],
            environment,
            onLine,
            ct);

    /// <summary>
    /// What the cluster currently holds for this release, or nothing where it holds none.
    /// </summary>
    /// <remarks>
    /// A missing release is not a failure — it is a first install, and the honest left side of that
    /// comparison is empty. The caller reads <see cref="HelmResult.Succeeded"/> and treats a failure as
    /// "nothing there" rather than as an error, because helm reports both the same way.
    /// </remarks>
    public Task<HelmResult> GetManifestAsync(
        string directory,
        string release,
        string @namespace,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken ct = default) =>
        RunAsync(
            directory,
            ["get", "manifest", release, "--namespace", @namespace],
            environment,
            onLine: null,
            ct);

    /// <summary>
    /// Installs the release, or upgrades it where it is already there.
    /// </summary>
    /// <remarks>
    /// <c>--install</c> so the first rollout and every later one are one command: without it a component's
    /// first deployment is a different code path from its second, and only one of them is exercised
    /// routinely.
    /// <para>
    /// The rollback flag makes a rollout that does not become ready roll back rather than stay half applied. The
    /// platform then sees a step that failed against a release that still serves the previous version. That state is
    /// true and recoverable. Without the flag, the release is neither.
    /// </para>
    /// <para>
    /// Helm 4 takes <c>--rollback-on-failure</c> and deprecates <c>--atomic</c> for it. Earlier versions take
    /// <c>--atomic</c>, because they do not know the new name. The version is the one the blueprint pins, so a
    /// blueprint that moves to helm 4 moves its flag with it.
    /// </para>
    /// </remarks>
    public Task<HelmResult> UpgradeAsync(
        string directory,
        string release,
        string chartPath,
        string @namespace,
        string valuesFile,
        TimeSpan timeout,
        IReadOnlyDictionary<string, string> environment,
        Action<string>? onLine = null,
        CancellationToken ct = default) =>
        RunAsync(
            directory,
            [
                "upgrade", release, chartPath,
                "--install",
                "--namespace", @namespace,
                "--create-namespace",
                "--values", valuesFile,
                RollbackOnFailure,
                .. ApplyFlags,
                .. PostRender,
                "--wait",
                "--timeout", $"{(int)timeout.TotalSeconds}s"
            ],
            environment,
            onLine,
            ct);

    private string RollbackOnFailure => RollbackFlagFor(version);

    private IReadOnlyList<string> ApplyFlags => ApplyFlagsFor(version);

    private IReadOnlyList<string> PostRender => postRender ?? [];

    /// <summary>
    /// The flags that tell helm to stamp an instance's marks on what it renders, for the helm version that will read
    /// them. Helm 3 is given the Worker's own executable and its arguments. Helm 4 is given the name of the plugin that
    /// starts the Worker (<see cref="HelmPostRenderer.PluginFile"/>), which helm finds through <c>HELM_PLUGINS</c>.
    /// </summary>
    /// <param name="command">
    /// How the Worker is started: its executable, and the assembly that <c>dotnet</c> runs where there is one.
    /// </param>
    internal static IReadOnlyList<string> PostRenderFlagsFor(string version, IReadOnlyList<string> command, InstanceMark mark) =>
        RunsPostRendererAsPlugin(version)
            ? ["--post-renderer", HelmPostRenderer.PluginName]
            :
            [
                "--post-renderer", command[0],
                .. HelmPostRenderer.Arguments(command, mark).SelectMany(argument => new[] { "--post-renderer-args", argument })
            ];

    /// <summary>Whether this helm runs a post-renderer only as a plugin, as helm 4 does.</summary>
    internal static bool RunsPostRendererAsPlugin(string version) => IsHelm4OrLater(version);

    /// <summary>The flag that rolls a failed upgrade back, for the helm version that will read it.</summary>
    internal static string RollbackFlagFor(string version) =>
        IsHelm4OrLater(version) ? "--rollback-on-failure" : "--atomic";

    /// <summary>
    /// The flags that make helm apply client-side, for the helm version that will read them. Helm 3 gets none: it
    /// knows no other way to apply, and has no flag for it.
    /// </summary>
    internal static IReadOnlyList<string> ApplyFlagsFor(string version) =>
        IsHelm4OrLater(version) ? ["--server-side=false"] : [];

    private static bool IsHelm4OrLater(string version) =>
        Version.TryParse(version.TrimStart('v').Split('-')[0], out var parsed) && parsed.Major >= 4;

    /// <summary>The hooks the release recorded, its tests among them, as YAML documents.</summary>
    public Task<HelmResult> GetHooksAsync(
        string directory,
        string release,
        string @namespace,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken ct = default) =>
        RunAsync(
            directory,
            ["get", "hooks", release, "--namespace", @namespace],
            environment,
            onLine: null,
            ct);

    /// <summary>Runs the release's tests and waits for them. Helm prints each test pod's log after them.</summary>
    public Task<HelmResult> TestAsync(
        string directory,
        string release,
        string @namespace,
        IReadOnlyDictionary<string, string> environment,
        TimeSpan timeout,
        Action<string>? onLine = null,
        CancellationToken ct = default) =>
        RunAsync(
            directory,
            ["test", release, "--namespace", @namespace, "--logs", "--timeout", $"{(int)timeout.TotalSeconds}s"],
            environment,
            onLine,
            ct);

    /// <summary>What the release is running now, as helm reports it.</summary>
    public Task<HelmResult> StatusAsync(
        string directory,
        string release,
        string @namespace,
        IReadOnlyDictionary<string, string> environment,
        Action<string>? onLine = null,
        CancellationToken ct = default) =>
        RunAsync(
            directory,
            ["status", release, "--namespace", @namespace, "--output", "json"],
            environment,
            onLine,
            ct);

    /// <summary>Every revision of the release, oldest first, as JSON.</summary>
    /// <remarks>What recovery reads to find the last revision that was actually serving.</remarks>
    public Task<HelmResult> HistoryAsync(
        string directory,
        string release,
        string @namespace,
        IReadOnlyDictionary<string, string> environment,
        CancellationToken ct = default) =>
        RunAsync(
            directory,
            ["history", release, "--namespace", @namespace, "--output", "json"],
            environment,
            onLine: null,
            ct);

    /// <summary>Returns the release to an earlier revision.</summary>
    /// <remarks>
    /// Recovery's answer to a release left <c>pending-upgrade</c> by an interrupted rollout: helm refuses to
    /// upgrade a release in that state, and will roll one back.
    /// </remarks>
    public Task<HelmResult> RollbackAsync(
        string directory,
        string release,
        int revision,
        string @namespace,
        TimeSpan timeout,
        IReadOnlyDictionary<string, string> environment,
        Action<string>? onLine = null,
        CancellationToken ct = default) =>
        RunAsync(
            directory,
            [
                "rollback", release, revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--namespace", @namespace,
                .. ApplyFlags,
                "--wait",
                "--timeout", $"{(int)timeout.TotalSeconds}s"
            ],
            environment,
            onLine,
            ct);

    /// <summary>Takes the release away.</summary>
    /// <remarks>
    /// Recovery's answer to a first install that was interrupted: there is no earlier revision to return to,
    /// and a release in <c>pending-install</c> refuses to be installed over.
    /// </remarks>
    public Task<HelmResult> UninstallAsync(
        string directory,
        string release,
        string @namespace,
        IReadOnlyDictionary<string, string> environment,
        Action<string>? onLine = null,
        CancellationToken ct = default) =>
        RunAsync(
            directory,
            ["uninstall", release, "--namespace", @namespace, "--wait"],
            environment,
            onLine,
            ct);

    /// <exception cref="ToolInterruptedException">
    /// The step was cancelled while helm was running. Helm is interrupted rather than abandoned. An abandoned helm
    /// would keep running with nobody reading it, and the release it was upgrading would be left for the next step
    /// to find.
    /// </exception>
    private async Task<HelmResult> RunAsync(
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

        foreach (var (key, value) in environment)
            start.Environment[key] = value;

        logger.LogInformation("helm {Arguments} in {Directory}", string.Join(' ', arguments), directory);

        var result = await ToolProcess.RunAsync(start, onLine, gracePeriod, logger, ct);

        return new HelmResult(result.ExitCode, result.Output, result.Error);
    }
}
