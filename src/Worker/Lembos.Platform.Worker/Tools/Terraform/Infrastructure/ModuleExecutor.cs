using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Tools.Execution.Configuration;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Tools.Execution.Toolchain;
using Lembos.Platform.Worker.Tools.Terraform.Workflows;
using StrawberryShake;

namespace Lembos.Platform.Worker.Tools.Terraform.Infrastructure;

/// <summary>
/// A module's half of an instance step group, applied with Terraform or OpenTofu: a workspace, a plan, an apply, and
/// the outputs after it. Each is recorded on the group's own steps, whatever the group builds: an environment's level,
/// a resource, or a component that a module deploys. A teardown group's plan destroys, and its apply half applies that
/// plan.
/// </summary>
/// <remarks>
/// <b>What is left once the bookkeeping is taken out.</b> The step lifecycle, the transcript relay and the heartbeat
/// have nothing to do with terraform, and a second tool would have copied them. They live in
/// <see cref="ToolStepRecorder"/>. What is here is the part that only terraform can do.
/// <para>
/// A group's tool decides which executor serves it, not what the group builds (ADR012). The group was prepared with a
/// <see cref="ModuleWorkContext"/> or a <c>HelmWorkContext</c>, and the workflow sends the work to the queue of
/// whichever it is. The tools share the bookkeeping in <see cref="ToolStepRecorder"/>. Everything else is their own.
/// </para>
/// <para>
/// <b>Each phase is on a step that its recorder moves</b> (<see cref="IStepRecorder"/>). The plan half ends once the
/// plan step records what it found. The apply half plans again, and applies only the plan that the Orchestrator matches
/// with the approved one.
/// </para>
/// </remarks>
internal sealed class ModuleExecutor(
    IOrchestratorInternalClient orchestrator,
    ArtifactAccess artifacts,
    ConnectionObserver connections,
    ToolchainProvisioner toolchain,
    StateBackendBootstrap stateBackend,
    AzureStateStorageSetup azureStateStorage,
    GcsStateBucketSetup gcsStateBucket,
    OrchestratorStateAddress stateAddress,
    WorkspaceConfig workspaceConfig,
    ILogger<TerraformCli> terraformLogger,
    ILogger<ToolStepRecorder> stepLogger,
    ToolStepTelemetry stepTelemetry)
{
    /// <summary>The bookkeeping — starting steps, keeping transcripts, heartbeating — shared by every tool.</summary>
    /// <remarks>
    /// One instance serves the whole pass, because it numbers each step's chunks, and an approved apply plans again in
    /// the same step that it then applies in.
    /// </remarks>
    private readonly ToolStepRecorder _steps = new(orchestrator, stepLogger, "module", stepTelemetry);

    /// <summary>
    /// An instance step group's plan half. It opens the workspace and plans in it, each on the group's own step, and
    /// goes no further: the plan step records what it found, and nothing is applied.
    /// </summary>
    /// <param name="init">
    /// The step the workspace is opened under. It is null when an earlier pass already ended that step. This pass then
    /// opens its workspace again under the plan's own step, ahead of the plan.
    /// </param>
    public Task<PlanFindings> PlanAsync(
        ModuleWorkContext context, IStepRecorder? init, IStepRecorder planStep, CancellationToken ct) =>
        PassAsync(
            context,
            async () =>
            {
                // A plan that will be applied is matched with the one approved by its fingerprint, so it has to have one.
                var (_, planned) = await OpenAndPlanAsync(
                    context, init, planStep, ct, needsFingerprint: !context.IsPreview);

                return (PlanFindings)planned.Report!;
            },
            ct);

    /// <summary>
    /// A drift check. It opens the workspace and makes a refresh-only plan in it, each on the group's own step, and
    /// reads from the plan what changed outside Terraform since its last apply (ADR005). Nothing is applied, and the
    /// plan is thrown away with the workspace.
    /// </summary>
    /// <param name="init">See <see cref="PlanAsync"/>.</param>
    public Task<DriftFindings> CheckDriftAsync(
        ModuleWorkContext context, IStepRecorder? init, IStepRecorder driftStep, CancellationToken ct) =>
        PassAsync(
            context,
            async () =>
            {
                var workspace = await _steps.PhaseAsync(
                    init ?? driftStep,
                    (relay, token) => OpenWorkspaceAsync(context, relay, token),
                    ct,
                    close: init is not null);

                var checkedDrift = await _steps.PhaseAsync(
                    driftStep,
                    (relay, token) => CheckDriftInAsync(workspace.Value, context.DriftIgnores, relay, token),
                    ct,
                    start: init is not null);

                return (DriftFindings)checkedDrift.Report!;
            },
            ct);

    /// <summary>
    /// Makes a refresh-only plan in an open workspace, and reads what changed outside Terraform from its document, not
    /// counting what <paramref name="ignores"/> leaves out.
    /// </summary>
    private static async Task<ToolStepOutcome<TerraformResult>> CheckDriftInAsync(
        Workspace workspace, IReadOnlyList<ResourceDriftIgnore>? ignores, Action<string> onLine, CancellationToken ct)
    {
        var result = await workspace.Terraform.PlanAsync(
            workspace.Directory, PlanFile, workspace.Environment, onLine: onLine, ct: ct, refreshOnly: true);

        if (!result.Succeeded)
            Fail($"{workspace.Terraform.Name} plan -refresh-only failed.", result.Transcript);

        var shown = await workspace.Terraform.ShowPlanAsync(workspace.Directory, PlanFile, workspace.Environment, ct);
        var readOnly = await TerraformReadOnlyAttributes.ForAsync(workspace.Directory, async () =>
        {
            var schema = await workspace.Terraform.ProvidersSchemaAsync(workspace.Directory, workspace.Environment, ct);
            return schema.Succeeded ? schema.Output : null;
        });

        // What was found is the report: a check that cannot say what it found has not checked.
        var found = TerraformDriftReader.Of(shown.Succeeded ? shown.Output : null, ignores, readOnly);

        if (found is null)
            Fail($"{workspace.Terraform.Name} show could not read the refresh-only plan back, so what changed cannot be said.", shown.Transcript);

        return new ToolStepOutcome<TerraformResult>(result, result.Transcript, found);
    }

    /// <summary>
    /// An instance step group's apply half. It plans again and applies that plan in the apply step, once the
    /// Orchestrator matches it with the approved one. Then it reads the outputs in the outputs step.
    /// </summary>
    /// <param name="apply">
    /// The step the plan is applied in. It is null when the step was skipped because the plan changed nothing, or when
    /// the step is done.
    /// </param>
    /// <param name="startApply">
    /// Asks the Orchestrator to start the apply step for the plan made again; false when it refused.
    /// </param>
    /// <returns>
    /// Whether the half went through. It is false when the Orchestrator refused the apply, and nothing was changed.
    /// </returns>
    public Task<bool> ApplyAsync(
        ModuleWorkContext context,
        IStepRecorder? apply,
        IStepRecorder outputs,
        Func<PlannedAgain, CancellationToken, Task<bool>> startApply,
        CancellationToken ct) =>
        PassAsync(context, () => ApplyApprovedAsync(context, apply, outputs, startApply, ct), ct);

    /// <summary>
    /// A teardown group's apply half. It plans the destroy again and applies it in the destroy step, once the
    /// Orchestrator matches it with the approved one. Nothing is read after it, because the Orchestrator ends the
    /// instance.
    /// </summary>
    /// <param name="startApply">
    /// Asks the Orchestrator to start the destroy step for the plan made again; false when it refused.
    /// </param>
    /// <returns>
    /// Whether the destroy went through; false when the Orchestrator refused it, and nothing was destroyed.
    /// </returns>
    public Task<bool> DestroyAsync(
        ModuleWorkContext context,
        IStepRecorder destroy,
        Func<PlannedAgain, CancellationToken, Task<bool>> startApply,
        CancellationToken ct) =>
        PassAsync(
            context, async () => await PlanAgainAndApplyAsync(context, destroy, startApply, ct) is not null, ct);

    private async Task<bool> ApplyApprovedAsync(
        ModuleWorkContext context,
        IStepRecorder? apply,
        IStepRecorder outputs,
        Func<PlannedAgain, CancellationToken, Task<bool>> startApply,
        CancellationToken ct)
    {
        Workspace workspace;

        if (apply is not null)
        {
            if (await PlanAgainAndApplyAsync(context, apply, startApply, ct) is not { } applied)
                return false;

            workspace = applied;
        }
        else
        {
            // Nothing to apply, and the outputs are still read: what stands there is recorded either way. Reading them
            // needs an initialised workspace, opened here under the outputs step.
            workspace = (await _steps.PhaseAsync(
                outputs, (relay, token) => OpenWorkspaceAsync(context, relay, token), ct, close: false)).Value;
        }

        await _steps.PhaseAsync(
            outputs,
            async (_, token) =>
            {
                var result = await workspace.Terraform.OutputAsync(workspace.Directory, workspace.Environment, token);

                if (!result.Succeeded)
                    Fail($"{workspace.Terraform.Name} output failed.", result.Transcript);

                // What stands is read beside the outputs, so every deployment says it, one that changed nothing too. It
                // only informs a reader: a state that cannot be shown fails nothing, and the step says so.
                var state = await workspace.Terraform.ShowStateAsync(workspace.Directory, workspace.Environment, token);
                var standing = state.Succeeded ? TerraformStateReader.Standing(state.Output) : null;

                return new ToolStepOutcome<TerraformResult>(
                    result,
                    $"Read {Count(result.Output)} output(s). {StandingLine(standing, state, workspace.Terraform.Name)}",
                    new OutputFindings(
                        TerraformOutputReader.Flatten(result.Output),
                        TerraformOutputReader.SensitiveNames(result.Output),
                        standing?.Listed,
                        standing?.Omitted ?? 0,
                        TerraformOutputReader.Types(result.Output)));
            },
            ct,
            start: apply is not null);

        return true;
    }

    /// <summary>
    /// Plans again under <paramref name="step"/>, and applies that plan in the same step once the Orchestrator matches
    /// it with the approved one. A teardown's work plans with <c>-destroy</c>, so what is applied destroys.
    /// </summary>
    /// <returns>
    /// The workspace the plan was applied in; null when the Orchestrator refused, and nothing was changed.
    /// </returns>
    private async Task<Workspace?> PlanAgainAndApplyAsync(
        ModuleWorkContext context,
        IStepRecorder step,
        Func<PlannedAgain, CancellationToken, Task<bool>> startApply,
        CancellationToken ct)
    {
        // The plan made a moment ago is the one applied, from the plan file this pass wrote: what the Orchestrator
        // matched is what changes the instance.
        var applied = await _steps.ApplyApprovedPlanAsync(
            step,
            async (hold, token) =>
            {
                var opened = await OpenWorkspaceAsync(context, hold, token);
                var planned = await PlanInAsync(context, opened.Value, hold, needsFingerprint: true, token);

                return new ToolStepOutcome<(Workspace Workspace, PlanFindings Changes)>(
                    (opened.Value, (PlanFindings)planned.Report!),
                    $"{opened.Transcript}\n{planned.Transcript}");
            },
            (planned, token) => startApply(
                new PlannedAgain(planned.Changes.Fingerprint!, planned.Changes.Changes, planned.Changes.Omitted), token),
            async (planned, relay, token) =>
            {
                var (result, log) = await planned.Workspace.Terraform.ApplyAsync(
                    planned.Workspace.Directory, PlanFile, planned.Workspace.Environment, onLine: relay, ct: token);

                // What it did to each resource the approved plan named, whether it went through or stopped part of the way.
                var applied = new AppliedFindings(
                    log.Changes(planned.Changes.Changes, result.Succeeded), planned.Changes.Omitted);

                if (!result.Succeeded)
                    Fail($"{planned.Workspace.Terraform.Name} apply failed.", result.Transcript, applied);

                return new ToolStepOutcome<Workspace>(planned.Workspace, result.Transcript, applied);
            },
            ct);

        return applied?.Value;
    }

    /// <summary>One pass of terraform against one workspace, however much of it the pass does.</summary>
    private async Task<T> PassAsync<T>(ModuleWorkContext context, Func<Task<T>> work, CancellationToken ct)
    {
        // No bound here: admission happened before this activity was polled for, by ToolSlotSupplier, so a
        // pass that reaches this point has a slot the worker decided it could afford (ADR012).
        try
        {
            // Every pass answers for the target it ran against: a plan reads the provider's API with the session
            // the broker issued, so getting through one proves the account answers and accepts it (ADR018). A module
            // reaching nothing ran against none.
            return context.TargetId is { } targetId
                ? await connections.ObserveTargetAsync(
                    targetId, context.Work.ToString(), () => WithCacheAsync(work, ct), reached: _ => true, ct)
                : await WithCacheAsync(work, ct);
        }
        finally
        {
            // Nothing after this pass reads its workspace, and it holds the work's variables and plan.
            WorkDirectories.Remove(workspaceConfig.WorkDirectory, context.Work.Id, stepLogger);
        }
    }

    private async Task<T> WithCacheAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        // Held for the whole pass, not just for init. Terraform links a provider out of the shared cache
        // into this workspace and execs it again on every phase, so the cache is in use until the last of
        // them has finished — and this is what stops another pass's recovery deleting it in between.
        //
        // Taking it is also when anything a previous pass found unusable gets thrown away: here is the one
        // moment that is safe, with the pass that found it finished and this one not yet started.
        using var cache = await PluginCacheLock.UseAsync(
            workspaceConfig.PluginCacheDirectory, terraformLogger, ct);

        return await work();
    }

    /// <summary>Opens the workspace and plans in it, each phase on the step it is recorded against.</summary>
    /// <param name="init">
    /// The step the workspace is opened under. It is null when the workspace is opened under
    /// <paramref name="planStep"/>, and the plan then goes on in that step.
    /// </param>
    /// <param name="needsFingerprint">See <see cref="PlanInAsync"/>.</param>
    private async Task<(Workspace Workspace, ToolStepOutcome<TerraformResult> Planned)> OpenAndPlanAsync(
        ModuleWorkContext context,
        IStepRecorder? init,
        IStepRecorder planStep,
        CancellationToken ct,
        bool needsFingerprint = false)
    {
        var workspace = await _steps.PhaseAsync(
            init ?? planStep,
            (relay, token) => OpenWorkspaceAsync(context, relay, token),
            ct,
            close: init is not null);

        var planned = await _steps.PhaseAsync(
            planStep,
            (relay, token) => PlanInAsync(context, workspace.Value, relay, needsFingerprint, token),
            ct,
            start: init is not null);

        return (workspace.Value, planned);
    }

    /// <summary>Plans in an open workspace, and reads the plan file back as what the plan's step reports.</summary>
    /// <param name="needsFingerprint">
    /// Whether the plan is to be matched with an approved one. If it is, a plan whose document cannot be read fails,
    /// rather than going on with no fingerprint to match.
    /// </param>
    private static async Task<ToolStepOutcome<TerraformResult>> PlanInAsync(
        ModuleWorkContext context,
        Workspace workspace,
        Action<string> onLine,
        bool needsFingerprint,
        CancellationToken ct)
    {
        // The same replacements in both halves, so the apply's plan matches the approved one.
        var result = await workspace.Terraform.PlanAsync(
            workspace.Directory, PlanFile, workspace.Environment, destroy: context.Destroy, onLine: onLine, ct: ct,
            replace: [.. (context.Imports ?? []).Where(import => import.Replace).Select(import => import.Address)]);

        if (!result.Succeeded)
            Fail($"{workspace.Terraform.Name} plan failed.", result.Transcript);

        // The plan as a document rather than as progress, read for its counts and its fingerprint. Deliberately
        // unstreamed.
        var shown = await workspace.Terraform.ShowPlanAsync(workspace.Directory, PlanFile, workspace.Environment, ct);

        var changes = TerraformPlanReader.Of(result.HasChanges, shown.Succeeded ? shown.Output : null);

        if (needsFingerprint && changes.Fingerprint is null)
        {
            Fail(
                $"{workspace.Terraform.Name} show could not read the plan back, so it could not be matched with the approved one.",
                shown.Transcript);
        }

        return new ToolStepOutcome<TerraformResult>(result, result.Transcript, changes);
    }

    /// <summary>
    /// Reports a terraform failure, noting the provider cache where that is what broke.
    /// </summary>
    /// <remarks>
    /// Temporal does the retry. This method only makes the retry worth taking. A corrupt cache fails every pass that
    /// links it, and fails them all in the same way, so retrying without clearing the cache only uses up the attempts.
    /// Everything else is thrown unchanged, because a plan that fails on the configuration will fail the same way
    /// twice.
    /// </remarks>
    /// <param name="found">
    /// What the work found before it failed, kept with the failure, such as how far an apply got.
    /// </param>
    [DoesNotReturn]
    private static void Fail(string what, string transcript, StepReport? found = null)
    {
        // Recorded, not deleted. Terraform links a provider out of the shared cache into every workspace
        // using it and keeps reading it for the length of the plan and the apply, so throwing one away here
        // would pull it out from under the passes going alongside this one — and what they report is the same
        // corruption that triggered it. One bad download became four failed passes and three more purges.
        // The next pass to open a workspace clears it, once nothing is reading.
        if (PluginCacheLock.ReportsCorruption(transcript))
            PluginCacheLock.MarkSuspect(transcript);

        // A lock somebody else holds is said first and plainly, with how to release it. Left in the
        // transcript it reads as one more terraform error, and the pass that would clear it is a person's.
        var message = TerraformLockReport.From(transcript) is { } held
            ? $"{what} {held.Describe()}\n{transcript}"
            : $"{what}\n{transcript}";

        if (found is not null)
            throw new FailedStepException(message, found);

        throw new InvalidOperationException(message);
    }

    /// <summary>
    /// What the outputs step says of the state it read: how many resources stand, or why none are named.
    /// </summary>
    private static string StandingLine(
        (IReadOnlyList<StandingResource> Listed, int Omitted)? standing, TerraformResult state, string tool) =>
        standing is { } read
            ? $"The state holds {read.Listed.Count + read.Omitted} resource(s)."
            : state.Succeeded
                ? "The state could not be read, so what stands is not recorded."
                : $"{tool} show failed, so what stands is not recorded: {state.Error.Trim()}";

    /// <summary>How many outputs a terraform output document holds.</summary>
    private static int Count(string outputsJson)
    {
        try
        {
            using var document = JsonDocument.Parse(
                string.IsNullOrWhiteSpace(outputsJson) ? "{}" : outputsJson);

            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().Count()
                : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private const string PlanFile = "tfplan";

    /// <summary>
    /// Everything a Terraform invocation needs, assembled fresh.
    /// </summary>
    /// <remarks>
    /// Rebuilt per activity rather than carried between activities. An activity may run on a different worker from the
    /// one before it, so a workspace passed through the workflow would name a directory that does not exist there. And
    /// a credential passed through would be written into the workflow history, which is the one place where a
    /// short-lived secret must never be durable.
    /// </remarks>
    private sealed record Workspace(
        string Directory,
        TerraformCli Terraform,
        IReadOnlyDictionary<string, string> Environment);

    /// <param name="onLine">
    /// Where init's output goes as it is produced. It is streamed like the phases after it, and for a stronger reason.
    /// A pass that seems to hang has usually stopped in provider download or backend negotiation, and without streaming
    /// none of that would reach the step until the phase has ended.
    /// </param>
    private async Task<ToolStepOutcome<Workspace>> OpenWorkspaceAsync(
        ModuleWorkContext context, Action<string> onLine, CancellationToken ct)
    {
        // A session per target the work resolved: the one it runs under, and one for each account or cluster its module's
        // providers were given (ADR011). Issued per activity, so none outlives the step it was issued for — and none at
        // all for a module that reaches nothing.
        var sessions = new Dictionary<Guid, IssuedSession>();

        foreach (var targetId in (context.Providers ?? []).Select(provider => provider.TargetId)
                     .Concat(context.TargetId is { } runsUnder ? [runsUnder] : [])
                     .Distinct())
        {
            sessions[targetId] = await IssueAsync(context, targetId, ct);
        }

        var root = WorkDirectories.Open(workspaceConfig.WorkDirectory, context.Work.Id, stepLogger);
        var checkout = Path.Combine(root, "artifact");
        var workspace = Path.Combine(root, "root");
        var providers = ProviderWorkspace.Write(Path.Combine(root, "secrets"), context, sessions);

        var fetched = await artifacts.FetchAsync(context.Artifact, checkout, context.Work.ToString(), ct);

        if (context.State is S3StateBackend bucket)
        {
            await stateBackend.EnsureAsync(
                context.Connection
                ?? throw new InvalidOperationException("State in S3 is kept in its account, and it names none."),
                bucket,
                sessions[context.TargetId!.Value] as AwsSession
                ?? throw new InvalidOperationException("State in S3 is kept in an AWS account, and its target issued no AWS session."),
                ct);
        }

        if (context.State is AzureRmStateBackend azure)
        {
            await azureStateStorage.EnsureAsync(
                azure,
                sessions[context.TargetId ?? throw new InvalidOperationException("State in Azure is kept in its subscription, and it names none.")],
                ct);
        }

        if (context.State is GcsStateBackend gcs)
        {
            await gcsStateBucket.EnsureAsync(
                gcs,
                sessions[context.TargetId ?? throw new InvalidOperationException("State in Cloud Storage is kept in its project, and it names none.")],
                ct);
        }

        var environment = new Dictionary<string, string>(providers.Environment, StringComparer.Ordinal);

        foreach (var (name, value) in await StateEnvironmentAsync(context, ct))
            environment[name] = value;

        await RootModule.WriteAsync(
            workspace,
            Path.GetRelativePath(workspace, fetched.ModuleDirectory),
            providers,
            context.State,
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(context.VariablesJson) ?? [],
            context.OutputNames,
            context.Imports ?? [],
            ct);

        var executable = context.ToolType == BlueprintToolType.OpenTofu
            ? await toolchain.OpenTofuAsync(context.ToolVersion, ct)
            : await toolchain.TerraformAsync(context.ToolVersion, ct);
        var terraform = new TerraformCli(
            executable, workspaceConfig.PluginCacheDirectory, workspaceConfig.CancellationGracePeriod,
            terraformLogger);

        var initialised = await terraform.InitAsync(
            workspace,
            RootModule.BackendConfig(context.State, context.Connection, providers),
            environment,
            onLine: onLine,
            ct: ct);

        if (!initialised.Succeeded)
            Fail($"{terraform.Name} init failed.", initialised.Transcript);

        // Read once init has chosen the release: the variable that stops registration differs between releases. A module
        // that configures its own azurerm block decides for itself.
        var lockFile = Path.Combine(workspace, ".terraform.lock.hcl");

        if (providers.Blocks.OfType<AzureProviderBlock>().Any(block => block.LocalName == "azurerm")
            && File.Exists(lockFile)
            && AzureRmRegistration.Setting(await File.ReadAllTextAsync(lockFile, ct)) is { } registration)
        {
            environment[registration.Key] = registration.Value;
        }

        // What this pass linked is what the sweeper must keep: use is the only signal it has.
        PluginCacheLock.TouchLinkedProviders(workspace, workspaceConfig.PluginCacheDirectory, terraformLogger);

        return new ToolStepOutcome<Workspace>(
            new Workspace(workspace, terraform, environment), initialised.Transcript);
    }

    /// <summary>
    /// The access to the state that the platform keeps for this work, as its backend reads it. It is issued per
    /// activity, as a session is. It is empty for state kept anywhere else.
    /// </summary>
    /// <remarks>
    /// A plan that may only ask is issued access that reads and locks and never writes. The Orchestrator decides which
    /// access to issue, from what the work is.
    /// </remarks>
    private async Task<IReadOnlyDictionary<string, string>> StateEnvironmentAsync(
        ModuleWorkContext context, CancellationToken ct)
    {
        if (context.State is not PlatformStateBackend platform)
            return new Dictionary<string, string>();

        var access = await orchestrator.IssueStateAccess.ExecuteAsync(context.Work.StateAccess(), ct);

        access.EnsureNoErrors(data => data.IssueStateAccess);

        var issued = access.Data?.IssueStateAccess.IssuedStateAccess
            ?? throw new InvalidOperationException($"No access to its state was issued for {context.Work}.");

        // The address is the Orchestrator's to say, and the work was prepared with it: a disagreement is work whose
        // state moved under it.
        if (!string.Equals(issued.Address, platform.Address, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The {context.Work} was prepared to keep its state at {platform.Address}, and the platform keeps it "
                + $"at {issued.Address}.");
        }

        return RootModule.StateEnvironment(await stateAddress.ForAsync(platform.Address, ct), issued.Username, issued.Password);
    }

    /// <summary>
    /// A session on <paramref name="targetId"/> for this work, which the Orchestrator issues only for a target the work
    /// resolved.
    /// </summary>
    private async Task<IssuedSession> IssueAsync(ModuleWorkContext context, Guid targetId, CancellationToken ct)
    {
        var session = await orchestrator.IssueExecutionTargetSession.ExecuteAsync(context.Work.SessionOn(targetId), ct);

        session.EnsureNoErrors(data => data.IssueExecutionTargetSession);

        var issued = session.Data?.IssueExecutionTargetSession.ExecutionTargetSession
            ?? throw new InvalidOperationException($"No session was issued for target {targetId}.");

        return IssuedSession.From(issued);
    }
}
