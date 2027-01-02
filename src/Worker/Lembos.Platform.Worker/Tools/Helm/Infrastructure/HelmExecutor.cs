using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Execution.Toolchain;
using Lembos.Platform.Worker.Tools.Helm.Workflows;
using StrawberryShake;

namespace Lembos.Platform.Worker.Tools.Helm.Infrastructure;

/// <summary>
/// Helm's half of an instance step group: a chart, a rendered manifest, a diff, an upgrade, and what is running after.
/// Each is recorded on the group's own steps. It serves a component rolled out as a chart, or a resource installed as
/// one. A teardown group renders nothing: its diff is what an uninstall removes, and its apply half uninstalls.
/// </summary>
/// <remarks>
/// The counterpart of <see cref="Lembos.Platform.Worker.Tools.Terraform.Infrastructure.ModuleExecutor"/>. Only what
/// helm can do is here. The step lifecycle, the transcript relay, the heartbeat and the failure recording are shared,
/// in <see cref="ToolStepRecorder"/>.
/// <para>
/// <b>Each phase is on a step its recorder moves</b> (<see cref="IStepRecorder"/>). The plan half ends at the diff, and
/// never changes the cluster. The apply half compares again and upgrades only when the Orchestrator matches the
/// difference with the approved one.
/// </para>
/// <para>
/// <b>No cache lock, unlike terraform.</b> That lock exists because a terraform pass links a provider of several
/// hundred megabytes out of a shared cache. A chart is a tarball of templates fetched per pass, and there is nothing
/// shared to compete for.
/// </para>
/// </remarks>
internal sealed class HelmExecutor(
    IOrchestratorInternalClient orchestrator,
    ArtifactAccess artifacts,
    ConnectionObserver connections,
    ToolchainProvisioner toolchain,
    WorkspaceConfig workspaceConfig,
    ILogger<HelmCli> helmLogger,
    ILogger<ToolStepRecorder> stepLogger,
    ToolStepTelemetry stepTelemetry)
{
    /// <summary>The bookkeeping — starting steps, keeping transcripts, heartbeating — shared by every tool.</summary>
    private readonly ToolStepRecorder _steps = new(orchestrator, stepLogger, "helm", stepTelemetry);

    /// <summary>
    /// An instance step group's plan half: reaches the cluster, renders the chart and compares it with what the release
    /// holds, each on the group's own step, and goes no further. Nothing in the cluster is changed, not even a release
    /// an interrupted rollout left pending: the apply half puts that right.
    /// </summary>
    /// <param name="init">The step the workspace is opened under; null where an earlier pass ended it.</param>
    /// <param name="render">The step the chart is rendered under; null where an earlier pass ended it.</param>
    /// <remarks>
    /// A phase whose step an earlier pass ended is done again under the next open step, since the diff needs both the
    /// workspace and the rendered manifest. A teardown has no render: it compares what the release holds with nothing
    /// at all.
    /// </remarks>
    public Task<DiffFindings> PlanAsync(
        HelmWorkContext context,
        IStepRecorder? init,
        IStepRecorder? render,
        IStepRecorder diff,
        CancellationToken ct) =>
        PassAsync(
            context,
            async () =>
            {
                var workspace = await _steps.PhaseAsync(
                    init ?? render ?? diff,
                    (relay, token) => OpenWorkspaceAsync(context, mayAct: false, relay, token),
                    ct,
                    close: init is not null);

                if (context.Destroy)
                {
                    var removal = await _steps.PhaseAsync(
                        diff,
                        (_, token) => RemovalAsync(workspace.Value, context, token),
                        ct,
                        start: init is not null);

                    return (DiffFindings)removal.Report!;
                }

                var rendered = await _steps.PhaseAsync(
                    render ?? diff,
                    (relay, token) => RenderAsync(workspace.Value, context, relay, token),
                    ct,
                    start: init is not null,
                    close: render is not null);

                var difference = await _steps.PhaseAsync(
                    diff,
                    (_, token) => DiffAsync(workspace.Value, context, rendered.Value, token),
                    ct,
                    start: render is not null);

                return (DiffFindings)difference.Report!;
            },
            reached: _ => false,
            ct);

    /// <summary>
    /// A drift check: reaches the cluster, then compares each object the release installed with the object as it is
    /// now, each on the group's own step (ADR005). Nothing in the cluster is changed: each comparison is a dry run, and
    /// a release that an interrupted rollout left pending is only reported.
    /// </summary>
    /// <param name="init">The step the workspace is opened under; null where an earlier pass ended it.</param>
    public Task<DriftFindings> CheckDriftAsync(
        HelmWorkContext context, IStepRecorder? init, IStepRecorder driftStep, CancellationToken ct) =>
        PassAsync(
            context,
            async () =>
            {
                var workspace = await _steps.PhaseAsync(
                    init ?? driftStep,
                    (relay, token) => OpenWorkspaceAsync(context, mayAct: false, relay, token, needsChart: false),
                    ct,
                    close: init is not null);

                var checkedDrift = await _steps.PhaseAsync(
                    driftStep,
                    (relay, token) => CheckDriftInAsync(workspace.Value, context, relay, token),
                    ct,
                    start: init is not null);

                return (DriftFindings)checkedDrift.Report!;
            },
            // Every object is read from the cluster, so a check that ends at all reached it.
            reached: _ => true,
            ct);

    /// <summary>
    /// An instance step group's apply half: compares again and upgrades in the upgrade step, once the Orchestrator
    /// matches the difference with the approved one, then reads the release status in the status step.
    /// </summary>
    /// <param name="upgrade">
    /// The step the release is upgraded in; null where it was skipped because nothing differed, or where it is done.
    /// </param>
    /// <param name="startApply">
    /// Asks the Orchestrator to start the upgrade step for the difference made again; false when it refused.
    /// </param>
    /// <returns>
    /// Whether the apply half went through; false when the Orchestrator refused the upgrade, and nothing was changed.
    /// </returns>
    public Task<bool> ApplyAsync(
        HelmWorkContext context,
        IStepRecorder? upgrade,
        IStepRecorder status,
        Func<PlannedAgain, CancellationToken, Task<bool>> startApply,
        CancellationToken ct) =>
        PassAsync(
            context,
            () => ApplyOnClusterAsync(context, upgrade, status, startApply, ct),
            reached: applied => applied,
            ct);

    private async Task<bool> ApplyOnClusterAsync(
        HelmWorkContext context,
        IStepRecorder? upgrade,
        IStepRecorder status,
        Func<PlannedAgain, CancellationToken, Task<bool>> startApply,
        CancellationToken ct)
    {
        Workspace workspace;

        if (upgrade is not null)
        {
            var upgraded = await _steps.ApplyApprovedPlanAsync(
                upgrade,
                async (hold, token) =>
                {
                    // This half may change the cluster, so a release an interrupted rollout left pending is put right
                    // before the chart is compared with it.
                    var opened = await OpenWorkspaceAsync(context, mayAct: true, hold, token);

                    // The rendered manifest is left out of the upgrade's transcript. What differs is what was
                    // approved, so the difference is kept instead.
                    var rendered = await RenderAsync(opened.Value, context, onLine: _ => { }, token);
                    var difference = await DiffAsync(opened.Value, context, rendered.Value, token);

                    foreach (var line in difference.Transcript.Split('\n'))
                        hold(line);

                    return new ToolStepOutcome<(Workspace Workspace, DiffFindings Changes, string Rendered)>(
                        (opened.Value, (DiffFindings)difference.Report!, rendered.Value),
                        $"{opened.Transcript}\n{difference.Transcript}");
                },
                (planned, token) => startApply(
                    new PlannedAgain(planned.Changes.Fingerprint, planned.Changes.Changes, planned.Changes.Omitted), token),
                async (planned, relay, token) =>
                {
                    var result = await UpgradeAsync(planned.Workspace, context, planned.Changes, planned.Rendered, relay, token);

                    return new ToolStepOutcome<Workspace>(planned.Workspace, result.Transcript, result.Report);
                },
                ct);

            if (upgraded is null)
                return false;

            workspace = upgraded.Value;
        }
        else
        {
            // Nothing differed, so nothing is upgraded and nothing in the cluster is changed. The status is still read:
            // what stands there is recorded either way.
            workspace = (await _steps.PhaseAsync(
                status,
                (relay, token) => OpenWorkspaceAsync(context, mayAct: false, relay, token),
                ct,
                close: false)).Value;
        }

        await _steps.PhaseAsync(
            status,
            async (_, token) =>
            {
                var read = await StatusAsync(workspace, context, token);

                // What stands is read beside the status, so every deployment says it, one that changed nothing too. It
                // only informs a reader: a manifest that cannot be read fails nothing, and the step says so.
                var manifest = await workspace.Helm.GetManifestAsync(
                    workspace.Directory, context.Release, context.Namespace, workspace.Environment, token);
                (IReadOnlyList<StandingResource> Listed, int Omitted)? standing =
                    manifest.Succeeded ? ReleaseManifestReader.Standing(manifest.Output, context.Namespace) : null;

                // The chart's own tests run before anything is read from what it installed, so a value they wait for is
                // there to be read, and nothing here waits for one (ADR012).
                var tested = await TestAsync(workspace, context, token);

                // A chart publishes nothing of its own: the Orchestrator reads its outputs from the level's sources, with
                // what is read here, once, from the objects its extract outputs name.
                var extracted = context.Extractions is { Count: > 0 } wanted
                    ? await ExtractAsync(workspace, context, wanted, token)
                    : ((JsonObject Values, IReadOnlyList<string> Lines)?)null;

                var held = standing is { } listed
                    ? $"{read.Transcript} It holds {listed.Listed.Count + listed.Omitted} object(s)."
                    : $"{read.Transcript} What it holds could not be read, so what stands is not recorded: {manifest.Error.Trim()}";

                return read with
                {
                    Transcript = string.Join('\n', [held, tested, .. extracted?.Lines ?? []]),
                    Report = new OutputFindings(
                        extracted is { Values.Count: > 0 } found ? found.Values.ToJsonString() : null,
                        [],
                        standing?.Listed,
                        standing?.Omitted ?? 0)
                };
            },
            ct,
            start: upgrade is not null);

        return true;
    }

    /// <summary>
    /// A teardown group's apply half: compares again what an uninstall removes, and uninstalls the release in the
    /// uninstall step once the Orchestrator matches the difference with the approved one. Nothing is read after it.
    /// The Orchestrator ends the instance.
    /// </summary>
    /// <param name="startApply">
    /// Asks the Orchestrator to start the uninstall step for the difference made again; false when it refused.
    /// </param>
    /// <returns>
    /// Whether the uninstall went through; false when the Orchestrator refused it, and nothing was removed.
    /// </returns>
    public Task<bool> UninstallAsync(
        HelmWorkContext context,
        IStepRecorder uninstall,
        Func<PlannedAgain, CancellationToken, Task<bool>> startApply,
        CancellationToken ct) =>
        PassAsync(
            context,
            () => UninstallApprovedAsync(context, uninstall, startApply, ct),
            reached: uninstalled => uninstalled,
            ct);

    private async Task<bool> UninstallApprovedAsync(
        HelmWorkContext context,
        IStepRecorder uninstall,
        Func<PlannedAgain, CancellationToken, Task<bool>> startApply,
        CancellationToken ct)
    {
        var uninstalled = await _steps.ApplyApprovedPlanAsync(
            uninstall,
            async (hold, token) =>
            {
                // This half may change the cluster, so a release an interrupted rollout left pending is put right
                // before what it holds is read.
                var opened = await OpenWorkspaceAsync(context, mayAct: true, hold, token);
                var removal = await RemovalAsync(opened.Value, context, token);

                foreach (var line in removal.Transcript.Split('\n'))
                    hold(line);

                return new ToolStepOutcome<(Workspace Workspace, DiffFindings Changes)>(
                    (opened.Value, (DiffFindings)removal.Report!),
                    $"{opened.Transcript}\n{removal.Transcript}");
            },
            (planned, token) => startApply(
                    new PlannedAgain(planned.Changes.Fingerprint, planned.Changes.Changes, planned.Changes.Omitted), token),
            async (planned, relay, token) =>
            {
                // Uninstalling a release that is not there fails, and what the teardown asked for is already true.
                if (!planned.Changes.HasChanges)
                    return new ToolStepOutcome<bool>(false, NotInstalled(context));

                var result = await planned.Workspace.Helm.UninstallAsync(
                    planned.Workspace.Directory, context.Release, context.Namespace, planned.Workspace.Environment,
                    onLine: relay, ct: token);
                var removed = AppliedFindings.Of(planned.Changes, result.Succeeded);

                if (!result.Succeeded)
                    Fail("helm uninstall failed.", result.Transcript, removed);

                return new ToolStepOutcome<bool>(true, result.Transcript, removed);
            },
            ct);

        return uninstalled is not null;
    }

    /// <summary>One pass of helm against one cluster, however much of it the pass does.</summary>
    /// <param name="reached">
    /// Whether the pass proves the cluster was reached (ADR018): rendering is local, and a release that cannot be read
    /// is taken to be a first install.
    /// </param>
    private async Task<T> PassAsync<T>(
        HelmWorkContext context, Func<Task<T>> work, Func<T, bool> reached, CancellationToken ct)
    {
        try
        {
            return await connections.ObserveTargetAsync(context.TargetId, context.Work.ToString(), work, reached, ct);
        }
        finally
        {
            // Nothing after this pass reads its workspace, and it holds the values and a credentialed kubeconfig.
            WorkDirectories.Remove(workspaceConfig.WorkDirectory, context.Work.Id, stepLogger);
        }
    }

    /// <summary>How long an upgrade may take to become ready before it is rolled back.</summary>
    /// <remarks>
    /// Helm's own default is five minutes, which is short for a first install that has to pull an image.
    /// Ten is long enough for that and still short enough that a stuck rollout is reported rather than
    /// held open — and <c>--rollback-on-failure</c> means the release goes back to what it was serving
    /// either way.
    /// </remarks>
    private static readonly TimeSpan UpgradeTimeout = TimeSpan.FromMinutes(10);

    /// <summary>The file helm is handed its values in.</summary>
    private const string ValuesFile = "values.json";

    /// <summary>The manifest this deployment would install, rendered from the chart and its values.</summary>
    private static async Task<ToolStepOutcome<string>> RenderAsync(
        Workspace workspace, HelmWorkContext context, Action<string> onLine, CancellationToken ct)
    {
        var result = await workspace.Helm.TemplateAsync(
            workspace.Directory, context.Release, workspace.ChartDirectory,
            context.Namespace, ValuesFile, workspace.Environment, onLine: onLine, ct: ct);

        if (!result.Succeeded)
            Fail("helm template failed.", result.Transcript);

        // The manifest as a document rather than as progress: it is what the diff compares against.
        return new ToolStepOutcome<string>(result.Output, result.Transcript);
    }

    /// <summary>
    /// What differs between what the release holds and <paramref name="rendered"/>, with what an instance step group's
    /// diff step reports of it. Where the version is redeployed, what changed in the cluster counts too
    /// (<see cref="DriftPutBack"/>).
    /// </summary>
    private static async Task<ToolStepOutcome<ManifestDifference>> DiffAsync(
        Workspace workspace, HelmWorkContext context, string rendered, CancellationToken ct)
    {
        var current = await workspace.Helm.GetManifestAsync(
            workspace.Directory, context.Release, context.Namespace, workspace.Environment, ct);

        var before = InstalledManifest(current);
        var diff = ManifestDiffResolver.Between(before, rendered);
        var (objectsChanged, fingerprint, changes, omitted) = ManifestFingerprintResolver.Of(before, rendered, context.Namespace);
        var difference = new DiffFindings(diff.HasChanges, objectsChanged, fingerprint, changes, omitted);

        if (!context.Redeploys || !current.Succeeded)
            return new ToolStepOutcome<ManifestDifference>(diff, diff.Transcript, difference);

        using var api = KubeApi.Open(workspace.Environment["KUBECONFIG"]);

        var drifted = DriftPutBack.Of(await KubernetesDriftCheck.CheckAsync(
            api, before, context.Release, context.Namespace, context.Mark, context.DriftIgnores ?? [], onLine: _ => { }, ct), difference);

        return new ToolStepOutcome<ManifestDifference>(
            diff,
            string.Join('\n', [diff.Transcript, .. DriftPutBack.Lines(drifted)]),
            DriftPutBack.Add(difference, drifted));
    }

    /// <summary>
    /// What the release installed, compared object by object with the cluster, with what a drift check's step reports
    /// of it.
    /// </summary>
    private static async Task<ToolStepOutcome<DriftFindings>> CheckDriftInAsync(
        Workspace workspace, HelmWorkContext context, Action<string> onLine, CancellationToken ct)
    {
        var current = await workspace.Helm.GetManifestAsync(
            workspace.Directory, context.Release, context.Namespace, workspace.Environment, ct);

        if (!current.Succeeded)
        {
            Fail(
                IsMissing(current)
                    ? $"Release '{context.Release}' is not installed in namespace '{context.Namespace}', so nothing it installed can be compared."
                    : "helm could not read what the release installed.",
                current.Transcript);
        }

        List<string> lines = [];

        void Say(string line)
        {
            lines.Add(line);
            onLine(line);
        }

        using var api = KubeApi.Open(workspace.Environment["KUBECONFIG"]);

        var found = await KubernetesDriftCheck.CheckAsync(
            api, current.Output, context.Release, context.Namespace, context.Mark, context.DriftIgnores ?? [], Say, ct);

        return new ToolStepOutcome<DriftFindings>(found, string.Join('\n', lines), found);
    }

    /// <summary>
    /// What an uninstall would remove: everything the release holds, compared with nothing at all, with what a
    /// teardown's diff step reports of it. A release that is not there has nothing to remove.
    /// </summary>
    /// <remarks>
    /// Stricter than the diff of an install, where a release that cannot be read is taken to be a first install. Here
    /// only a release helm says it cannot find is taken to be gone. Any other failure fails the step, because taking it
    /// for gone would end the instance while what the release installed still runs.
    /// </remarks>
    private static async Task<ToolStepOutcome<ManifestDifference>> RemovalAsync(
        Workspace workspace, HelmWorkContext context, CancellationToken ct)
    {
        var current = await workspace.Helm.GetManifestAsync(
            workspace.Directory, context.Release, context.Namespace, workspace.Environment, ct);

        if (!current.Succeeded && !IsMissing(current))
            Fail("helm could not read what the release holds.", current.Transcript);

        var before = current.Succeeded ? current.Output : string.Empty;
        var diff = ManifestDiffResolver.Between(before, string.Empty);
        var (objectsChanged, fingerprint, changes, omitted) = ManifestFingerprintResolver.Of(before, string.Empty, context.Namespace);

        // Whether there is a release, not whether it holds objects: a release with an empty manifest is still one to
        // uninstall.
        return new ToolStepOutcome<ManifestDifference>(
            diff,
            current.Succeeded ? diff.Transcript : NotInstalled(context),
            new DiffFindings(current.Succeeded, objectsChanged, fingerprint, changes, omitted));
    }

    /// <summary>Whether helm failed to read a release because there is none.</summary>
    internal static bool IsMissing(HelmResult result) =>
        !result.Succeeded && result.Error.Contains("release: not found", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What a release installed, as the left side of a diff: nothing where helm cannot find the release, which is a
    /// first install.
    /// </summary>
    /// <remarks>
    /// Any other failure is not read as nothing. Otherwise an unreachable cluster would read as nothing, and its diff
    /// would plan every object as new over a release that exists.
    /// </remarks>
    internal static string InstalledManifest(HelmResult current) =>
        current.Succeeded ? current.Output
        : IsMissing(current) ? string.Empty
        : throw new InvalidOperationException($"helm could not read what the release installed.\n{current.Transcript}");

    private static string NotInstalled(HelmWorkContext context) =>
        $"Release '{context.Release}' is not installed in namespace '{context.Namespace}'. Nothing to remove.";

    /// <param name="approved">
    /// The difference the upgrade was approved for. Its objects are reported as done or unfinished.
    /// </param>
    /// <param name="rendered">
    /// What the upgrade installs. Warnings about its workloads are shown while helm waits.
    /// </param>
    private static async Task<ToolStepOutcome<HelmResult>> UpgradeAsync(
        Workspace workspace,
        HelmWorkContext context,
        DiffFindings approved,
        string rendered,
        Action<string> onLine,
        CancellationToken ct)
    {
        // Helm prints nothing while it waits, so what keeps the rollout from starting is read from the cluster meanwhile.
        using var api = KubeApi.Open(workspace.Environment["KUBECONFIG"]);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var watched = RolloutWarnings.WatchAsync(
            api, RolloutWarnings.WorkloadsIn(rendered, context.Namespace), DateTimeOffset.UtcNow.AddSeconds(-5), onLine,
            waiting.Token);

        HelmResult result;

        try
        {
            result = await workspace.Helm.UpgradeAsync(
                workspace.Directory, context.Release, workspace.ChartDirectory,
                context.Namespace, ValuesFile, UpgradeTimeout, workspace.Environment,
                onLine: onLine, ct: ct);
        }
        finally
        {
            await waiting.CancelAsync();
            await watched;
        }

        var upgraded = AppliedFindings.Of(approved, result.Succeeded);

        if (!result.Succeeded)
            Fail("helm upgrade failed.", result.Transcript, upgraded);

        return new ToolStepOutcome<HelmResult>(result, result.Transcript, upgraded);
    }

    /// <summary>What the release is running once the upgrade has finished.</summary>
    private static async Task<ToolStepOutcome<HelmResult>> StatusAsync(
        Workspace workspace, HelmWorkContext context, CancellationToken ct)
    {
        var result = await workspace.Helm.StatusAsync(
            workspace.Directory, context.Release, context.Namespace, workspace.Environment, onLine: null, ct: ct);

        if (!result.Succeeded)
            Fail("helm status failed.", result.Transcript);

        return new ToolStepOutcome<HelmResult>(
            result, $"Release '{context.Release}' in namespace '{context.Namespace}'.");
    }

    private static readonly TimeSpan TestTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The release's tests, run and waited for where its chart has any, with each test pod's log in what is returned.
    /// Where it has none, a line that says so. A failing test fails the step, though the release stays installed, as
    /// Helm leaves it.
    /// </summary>
    private static async Task<string> TestAsync(Workspace workspace, HelmWorkContext context, CancellationToken ct)
    {
        var hooks = await workspace.Helm.GetHooksAsync(
            workspace.Directory, context.Release, context.Namespace, workspace.Environment, ct);

        if (!hooks.Succeeded)
            Fail("helm get hooks failed, so whether the chart has tests is not known.", hooks.Transcript);

        if (!ReleaseTests.ArePresent(hooks.Output))
            return "The chart has no tests.";

        var tested = await workspace.Helm.TestAsync(
            workspace.Directory, context.Release, context.Namespace, workspace.Environment, TestTimeout, onLine: null, ct);

        if (!tested.Succeeded)
            Fail("The chart's tests failed.", tested.Transcript);

        return tested.Transcript;
    }

    /// <summary>What the level's extract outputs read from the objects the release installed, each read once.</summary>
    private static async Task<(JsonObject Values, IReadOnlyList<string> Lines)> ExtractAsync(
        Workspace workspace, HelmWorkContext context, IReadOnlyList<ObjectExtraction> wanted, CancellationToken ct)
    {
        using var api = KubeApi.Open(workspace.Environment["KUBECONFIG"]);
        return await ObjectExtractions.ReadAsync(api, context.Namespace, wanted, ct);
    }

    /// <summary>Everything a helm invocation needs, assembled fresh.</summary>
    /// <remarks>
    /// Rebuilt per activity rather than carried between them, for the same reason as a terraform workspace: an
    /// activity may run on a different worker from the one before it, and a credential passed through the
    /// workflow would be written into its history. That history is the one place a short-lived secret must
    /// never be durable.
    /// </remarks>
    private sealed record Workspace(
        string Directory,
        string ChartDirectory,
        HelmCli Helm,
        IReadOnlyDictionary<string, string> Environment);

    /// <param name="mayAct">
    /// Whether this pass may change the cluster. Recovering a release left pending changes it. A plan held for a
    /// person may not change it, and says what the apply will do instead.
    /// </param>
    /// <param name="needsChart">
    /// Whether the chart is fetched. A drift check passes false, because it compares what the release recorded. An
    /// uninstall never fetches the chart, whatever this says, because it removes what the release recorded.
    /// </param>
    private async Task<ToolStepOutcome<Workspace>> OpenWorkspaceAsync(
        HelmWorkContext context, bool mayAct, Action<string> onLine, CancellationToken ct, bool needsChart = true)
    {
        var session = await orchestrator.IssueExecutionTargetSession.ExecuteAsync(
            context.Work.SessionOn(context.TargetId), ct);

        session.EnsureNoErrors(data => data.IssueExecutionTargetSession);

        var issued = session.Data?.IssueExecutionTargetSession.ExecutionTargetSession
            ?? throw new InvalidOperationException("No session was issued for this target.");

        var root = WorkDirectories.Open(workspaceConfig.WorkDirectory, context.Work.Id, stepLogger);
        var checkout = Path.Combine(root, "chart");
        string chartDirectory;
        string resolved;

        if (context.Destroy || !needsChart)
        {
            // Uninstalling and checking for drift need no chart: each works from what the release recorded it installed.
            Directory.CreateDirectory(checkout);
            chartDirectory = checkout;
            resolved = context.Destroy ? "(not fetched: nothing is installed)" : "(not fetched: what the release installed is compared)";
        }
        else
        {
            onLine($"Fetching {context.ChartName} from {context.Chart.Location} at {context.Chart.Reference}.");

            var fetched = await artifacts.FetchAsync(context.Chart, checkout, context.Work.ToString(), ct);
            chartDirectory = fetched.ModuleDirectory;
            resolved = fetched.ResolvedDigest;

            onLine($"Chart resolved to {resolved}.");
        }

        await File.WriteAllTextAsync(Path.Combine(root, ValuesFile), context.ValuesJson, ct);

        var cluster = IssuedSession.From(issued);
        var credentials = KubeSession.Write(root, cluster);

        onLine(cluster is KubeApiSession { Host: var host }
            ? $"Reaching {host}, namespace {context.Namespace}."
            : $"Reaching the cluster its kubeconfig names, namespace {context.Namespace}.");

        var executable = await toolchain.HelmAsync(context.HelmVersion, ct);

        onLine($"Using helm {context.HelmVersion}.");

        var (postRender, environment) = context.Mark is { } mark
            ? await MarkingAsync(root, context.HelmVersion, mark, credentials, ct)
            : ([], credentials);

        var helm = new HelmCli(
            executable, context.HelmVersion, workspaceConfig.CancellationGracePeriod, helmLogger, postRender);

        var recovered = await RecoverAsync(helm, root, context, environment, mayAct, onLine, ct);

        return new ToolStepOutcome<Workspace>(
            new Workspace(root, chartDirectory, helm, environment),
            $"Chart {context.ChartName} at {resolved}, helm {context.HelmVersion}."
            + (recovered is null ? string.Empty : $"\n{recovered}"));
    }

    /// <summary>
    /// How this step's renders and installs stamp the instance's marks on what the chart renders (ADR012): the flags
    /// helm is given, and the environment it runs with. For helm 4, the plugin it runs is written into the step's own
    /// directory and found through <c>HELM_PLUGINS</c>, so no plugin outlives the step or is shared with another.
    /// </summary>
    private static async Task<(IReadOnlyList<string> Flags, IReadOnlyDictionary<string, string> Environment)> MarkingAsync(
        string root, string helmVersion, InstanceMark mark, IReadOnlyDictionary<string, string> environment, CancellationToken ct)
    {
        var command = HelmPostRenderer.SelfCommand();
        var flags = HelmCli.PostRenderFlagsFor(helmVersion, command, mark);

        if (!HelmCli.RunsPostRendererAsPlugin(helmVersion))
            return (flags, environment);

        var plugins = Path.Combine(root, "helm-plugins");
        var plugin = Path.Combine(plugins, HelmPostRenderer.PluginName);
        Directory.CreateDirectory(plugin);
        await File.WriteAllTextAsync(Path.Combine(plugin, "plugin.yaml"), HelmPostRenderer.PluginFile(command, mark), ct);

        return (flags, new Dictionary<string, string>(environment, StringComparer.Ordinal) { ["HELM_PLUGINS"] = plugins });
    }

    /// <summary>
    /// Puts right a release an interrupted pass left pending, before this pass plans against it (ADR012). A pass that
    /// may not change the cluster only reports what the apply will do.
    /// </summary>
    /// <remarks>
    /// <b>The cancel's other half.</b> Helm has no lock to release. What an interrupted install or upgrade
    /// leaves is a release in <c>pending-install</c> or <c>pending-upgrade</c>, which refuses every later
    /// upgrade with "another operation is in progress". Returning it to the last revision that was serving —
    /// or uninstalling a first install that never served anything — is what lets the next pass go on. It
    /// is written in the transcript rather than done quietly.
    /// </remarks>
    /// <returns>
    /// What was written about it, for the step's transcript; null where there was nothing to put right.
    /// </returns>
    private async Task<string?> RecoverAsync(
        HelmCli helm,
        string directory,
        HelmWorkContext context,
        IReadOnlyDictionary<string, string> environment,
        bool mayAct,
        Action<string> onLine,
        CancellationToken ct)
    {
        // A release that does not exist is a first install, and there is nothing to recover.
        var status = await helm.StatusAsync(
            directory, context.Release, context.Namespace, environment, onLine: null, ct: ct);

        if (!status.Succeeded)
            return null;

        var history = await helm.HistoryAsync(directory, context.Release, context.Namespace, environment, ct);

        if (HelmRecoveryReport.From(status.Output, history.Succeeded ? history.Output : "[]") is not { } recovery)
            return null;

        if (!mayAct)
        {
            var deferred = recovery.Defer(context.Release, context.IsPreview);
            onLine(deferred);
            return deferred;
        }

        var described = recovery.Describe(context.Release);
        onLine(described);

        var result = recovery.RollbackTo is { } revision
            ? await helm.RollbackAsync(
                directory, context.Release, revision, context.Namespace, UpgradeTimeout, environment, onLine, ct)
            : await helm.UninstallAsync(directory, context.Release, context.Namespace, environment, onLine, ct);

        if (!result.Succeeded)
            Fail("helm could not put right the release an interrupted pass left behind.", result.Transcript);

        return $"{described}\n{result.Transcript}";
    }

    /// <summary>Reports a helm failure with what it printed.</summary>
    /// <remarks>
    /// No cache to mark suspect, unlike terraform's: there is no shared provider directory a bad download
    /// could poison, so every failure here is thrown unchanged.
    /// </remarks>
    /// <param name="found">
    /// What the work found before it failed, kept with the failure: for an upgrade, the objects it was working on.
    /// </param>
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void Fail(string what, string transcript, StepReport? found = null) =>
        throw (found is null
            ? new InvalidOperationException($"{what}\n{transcript}")
            : new FailedStepException($"{what}\n{transcript}", found));
}
