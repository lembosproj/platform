using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Dialogs;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class WorkflowGroupView : LembosComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public IWorkflowGroupFields Group { get; set; } = null!;

    /// <summary>
    /// What the group is called here: its node's name in the graph, such as "eu-west", "Foundation" or "Entry".
    /// </summary>
    [Parameter] public string Title { get; set; } = string.Empty;

    /// <summary>
    /// The box the graph draws the group in, such as "northwind/prod". It is shown under the title, so a slot's name
    /// never seems to mean the slots of two environments. Null for a group drawn in no box.
    /// </summary>
    [Parameter] public string? Where { get; set; }

    /// <summary>What the group did in the attempt shown. Null where the attempt has not reached it.</summary>
    [Parameter] public IWorkflowExecutionFields? Execution { get; set; }

    /// <summary>
    /// The labels of the other groups of the workflow, by key. They name the groups this one follows.
    /// </summary>
    [Parameter] public IReadOnlyDictionary<string, string> LabelsByKey { get; set; } = new Dictionary<string, string>();

    /// <summary>
    /// The environment the workflow is about, where its subject is an environment. A drain's wait reads its slot's
    /// occupants from it.
    /// </summary>
    [Parameter] public Guid? EnvironmentId { get; set; }

    /// <summary>The step open, from the address.</summary>
    [Parameter] public string? OpenStep { get; set; }

    /// <summary>The address that opens a step of this group.</summary>
    [Parameter, EditorRequired] public Func<string, string> StepHref { get; set; } = null!;

    /// <summary>
    /// Whether the attempt shown is the workflow's latest. A person acts only on that one: an earlier attempt is
    /// history.
    /// </summary>
    [Parameter] public bool IsLatestAttempt { get; set; } = true;

    /// <summary>Raised once an action was taken, so the details read the workflow again.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    private bool _acting;

    // ── The steps as a picker, on a narrow screen ──

    private readonly string _stepsId = $"wf-steps-{Guid.NewGuid():N}";

    private bool _stepsOpen;

    /// <summary>The step and group the picker was last drawn for. Picking another one closes the picker.</summary>
    private (string? Group, string? Step) _pickedFor;

    private IWorkflowGroupStepFields? Picked =>
        OpenStep is { } key ? Group.Steps.Cast<IWorkflowGroupStepFields>().FirstOrDefault(step => step.Key == key) : null;

    private void ToggleSteps() => _stepsOpen = !_stepsOpen;


    private IReadOnlyList<IGroupOutputFields> Outputs =>
        Execution is null ? [] : [.. Execution.Outputs.Cast<IGroupOutputFields>()];

    private IWorkflowStepFields? RanOf(string key) =>
        Execution?.Steps.Cast<IWorkflowStepFields>().FirstOrDefault(step => step.StepKey == key);

    /// <summary>
    /// The mark of the tool the group works with, at the head of its logs. Null for a group that no tool works on.
    /// </summary>
    private Lembos.Components.Icons.Brand? ToolBrand =>
        Group is IInstanceStepGroupFields instance ? ProviderBrands.Of(instance.Tool.ToString()) : null;

    /// <summary>
    /// A destination's approval is recorded as the release's. Any other approval is recorded as the plan's.
    /// </summary>
    private bool IsDestination => Group is IDestinationStepGroupFields;

    /// <summary>
    /// Where the group works, and with what: the box it is drawn in, and its tool. The title already names the slot or
    /// level, so it is not shown again.
    /// </summary>
    private string? Facts
    {
        get
        {
            var said = string.Join(" · ", new[]
            {
                Where,
                (Group as IInstanceStepGroupFields)?.Tool.ToString(),
                Group switch
                {
                    ITeardownStepGroupFields { SnapshotBeforeDestroy: true } => "snapshot before destroy",
                    IDrainStepGroupFields { EndsSlot: true } => "the slot ends once it is empty",
                    _ => null
                }
            }.OfType<string>());

            return said.Length > 0 ? said : null;
        }
    }

    /// <summary>The group's whole name, for a screen reader: its title and the box it is drawn in.</summary>
    private string FullTitle => Where is { } where ? $"{Title}, {where}" : Title;

    /// <summary>The groups this one follows, by their labels.</summary>
    private string? WaitsFor =>
        Group.DependsOn.Count == 0
            ? null
            : string.Join(", ", Group.DependsOn.Select(key => LabelsByKey.GetValueOrDefault(key, key)));

    /// <summary>
    /// The plan or diff that a policy step's approvals agree to. It is the last one that ran before the step, in the
    /// group's order. Null where they agree to a release rather than a plan.
    /// </summary>
    private (string Key, string Label, IWorkflowStepFields Ran)? AgreesTo(string policyKey)
    {
        var steps = Group.Steps.Cast<IWorkflowGroupStepFields>().ToList();
        var before = steps.TakeWhile(step => step.Key != policyKey);

        foreach (var step in before.Reverse())
        {
            if (step.Type is WorkflowStepType.Plan or WorkflowStepType.Diff && RanOf(step.Key) is { Status: StepStatus.Succeeded } ran)
                return (step.Key, step.Label, ran);
        }

        return null;
    }

    /// <summary>
    /// A policy step whose rules asked for people. It holds the approvals, whether owed, given or refused.
    /// </summary>
    private static bool AsksApprovals(IWorkflowStepFields ran) =>
        ran is { Type: WorkflowStepType.EvaluatePolicy, Report: IPolicyReportFields { Approvals: not null } };

    /// <summary>
    /// What the list of steps beside the step shows for each one: how long it took, has been running or has waited. It
    /// is the same for every step. What a step found is shown in its own head when it is open.
    /// </summary>
    private static string? SummaryOf(IWorkflowStepFields? ran) =>
        ran is null ? null
        : WasInterrupted(ran) ? RetryTime(ran, "retry in") ?? "retrying"
        : Duration(ran);

    /// <summary>
    /// The step's time in its head: "took 3s", "running for 2m 5s", "waiting for 8m 0s", "tried again in 4m 10s",
    /// "due 8s ago".
    /// </summary>
    private static string? TimeOf(IWorkflowStepFields? ran) =>
        ran is not null && WasInterrupted(ran)
            ? RetryTime(ran, "tried again in")
        : Duration(ran) is { Length: > 0 } took
            ? ran!.Status switch
            {
                StepStatus.Running => $"running for {took}",
                StepStatus.Waiting => $"waiting for {took}",
                _ => $"took {took}"
            }
            : null;

    /// <summary>
    /// When a step that waits to be tried again is tried, counted down to the time the server says it is due, then up
    /// from it. Only the time is said: what the next worker is doing by then, the server does not know.
    /// </summary>
    private static string? RetryTime(IWorkflowStepFields ran, string ahead)
    {
        var now = DateTimeOffset.UtcNow;

        return WorkflowPresentation.RetryIn(ran, now) is { } left ? $"{ahead} {left}"
            : WorkflowPresentation.RetryDueAgo(ran, now) is { } past ? $"due {past} ago"
            : null;
    }

    /// <summary>
    /// A word for the step's status where the status's own word says less: for a step not reached, or one being tried
    /// again.
    /// </summary>
    private static string? StatusLabelOf(IWorkflowStepFields? ran) =>
        ran is null ? "Not reached" : WasInterrupted(ran) ? "Retrying" : null;

    /// <summary>
    /// What a waiting step's notice names, as a link. It is the component or resource that the destination waits for to
    /// be built, as the server names it. Null for any other step, and for a kind with no page of its own.
    /// </summary>
    private NoticeLink? NoticeLinkOf(IWorkflowStepFields? ran) =>
        ran is { Status: StepStatus.Waiting } && Execution?.AwaitsDependency is { } dependency
        && EntityTypes.All.FirstOrDefault(type => type.TypeName == dependency.Type && type.Built) is { } kind
            ? new NoticeLink(dependency.Name, kind.HrefFor(dependency.Id))
            : null;

    /// <summary>
    /// The one line a reader should know first, and how it is drawn: why the step failed, what it waits for, or why it
    /// did not run. None for a step that went through.
    /// </summary>
    private (string? Notice, string Tone) NoticeOf(IWorkflowStepFields? ran) => ran switch
    {
        null => ($"Not reached in this attempt{(WaitsFor is { Length: > 0 } before ? $": it follows {before}" : null)}.", "quiet"),
        { Error.Length: > 0 } => (ran.Error, "error"),
        { RetryAt: { } due } when WasInterrupted(ran) =>
            ($"{ran.Reason} The next try is due at about {WorkflowPresentation.When(due)}.", "wait"),
        { Reason.Length: > 0 } => (ran.Reason, ran.Status switch
        {
            StepStatus.Waiting or StepStatus.Pending => "wait",
            StepStatus.Failed or StepStatus.Rejected => "error",
            _ => "quiet"
        }),
        _ => (null, "quiet")
    };

    /// <summary>What the step found, shown after its name, over its details: "Plan · 1 to change".</summary>
    private static string? Phrase(IWorkflowStepFields? ran) => ran?.Report switch
    {
        IPlanReportFields { HasChanges: false } or IDiffReportFields { HasChanges: false } => "no changes",
        IPlanReportFields plan => WorkflowPresentation.ChangesPhrase(plan.Add ?? 0, plan.Change ?? 0, plan.Destroy ?? 0),
        IDiffReportFields { ObjectsChanged: { } objects } => objects == 1 ? "1 object to change" : $"{objects} objects to change",
        IApplyChangesFields { Changes: { } applied } => WorkflowPresentation.AppliedPhrase([.. applied.Cast<IAppliedChangeFields>()]),
        IDestroyChangesFields { Changes: { } destroyed } => WorkflowPresentation.AppliedPhrase([.. destroyed.Cast<IAppliedChangeFields>()]),
        IUpgradeChangesFields { Changes: { } upgraded } => WorkflowPresentation.AppliedPhrase([.. upgraded.Cast<IAppliedChangeFields>()]),
        IUninstallChangesFields { Changes: { } removed } => WorkflowPresentation.AppliedPhrase([.. removed.Cast<IAppliedChangeFields>()]),
        _ => WorkflowPresentation.StepSummary(ran)
    };

    /// <summary>A step that did not run, drawn quieter than one that did.</summary>
    private static bool Quiet(StepStatus status) =>
        status is StepStatus.Pending or StepStatus.Inactive or StepStatus.Skipped or StepStatus.Superseded;

    /// <summary>
    /// Whether the step has a log to show: a tool printed one, or is printing it now. A step that the Orchestrator runs
    /// itself — policy, an approval, a wait — prints nothing. It says what it found in its report instead.
    /// </summary>
    private static bool HasLog(IWorkflowStepFields ran) =>
        ran.Transcript is not null || ran.Status == StepStatus.Running || WasInterrupted(ran);

    /// <summary>
    /// A step whose worker went away from it. The step is pending again but has started, and what it printed is kept
    /// for the next try to follow. Its reason says why.
    /// </summary>
    private static bool WasInterrupted(IWorkflowStepFields ran) => WorkflowPresentation.WaitsToRetry(ran);

    /// <summary>
    /// A finished step whose whole log is one line. The line is shown as a note over its report, not framed as a log.
    /// </summary>
    private static bool IsOneLine(IWorkflowStepFields ran) =>
        ran.Status != StepStatus.Running && ran.Transcript is IStepTranscriptFields { Lines: 1 };

    /// <summary>
    /// Whether the reader chose the log over the report, for a step that has both. It is kept as the reader moves
    /// between steps, so a reader going through the logs stays in the logs.
    /// </summary>
    private bool _showLog;

    /// <summary>The word the log is chosen by, beside the report's own name.</summary>
    private const string LogView = "Log";

    private void ChooseView(string view) => _showLog = view == LogView;

    /// <summary>
    /// What a step's report is called beside its log, where the step has both and the report is worth reading on its
    /// own. Such reports are a plan's or a diff's changes, what the instance published, and what the configuration
    /// resolved to. Null shows whichever the step has. The two are shown one at a time, since each fills the pane. A
    /// list of changes over a log of a thousand lines would leave both too short to read.
    /// </summary>
    private static string? ChoiceOf(IWorkflowStepFields ran)
    {
        if (!HasLog(ran) || IsOneLine(ran))
            return null;

        return ran.Report switch
        {
            IPlanReportFields { HasChanges: true } and IPlanChangesFields { Changes: not null } => "Changes",
            IDriftReportFields drift when drift.Drifted.Count + drift.Unchanged.Count > 0 => "Resources",
            IDiffReportFields { HasChanges: true } and IDiffChangesFields { Changes: not null } => "Changes",
            IApplyChangesFields { Changes.Count: > 0 } or IDestroyChangesFields { Changes.Count: > 0 }
                or IUpgradeChangesFields { Changes.Count: > 0 } or IUninstallChangesFields { Changes.Count: > 0 } => "Changes",
            IPublishedOutputsFields or IReleaseStatusFields => "Outputs",
            IResolvedConfigurationReportFields => "Details",
            _ => null
        };
    }

    /// <summary>
    /// Whether the step's log takes the rest of the pane. It does where the log is what the step did. A step that read
    /// what the instance published shows it in its table, and its log stays as short as it is.
    /// </summary>
    private static bool FillsWithLog(IWorkflowStepFields ran) =>
        ran.Type is not (WorkflowStepType.ReadOutputs or WorkflowStepType.ReadStatus);

    private static string Duration(IWorkflowStepFields? ran) =>
        ran?.StartedAt is { } started && ran.Status is not StepStatus.Pending
            ? WorkflowPresentation.Took(started, ran.CompletedAt, DateTimeOffset.UtcNow)
            : string.Empty;

    /// <summary>
    /// The step as the transcript reads it: by its execution's id, with its totals and what retention kept.
    /// </summary>
    private RunTranscript.Phase PhaseOf(IWorkflowGroupStepFields step, IWorkflowStepFields ran)
    {
        IStepTranscriptFields? transcript = ran.Transcript;

        return new RunTranscript.Phase(
            step.Key,
            step.Label,
            ran.Id,
            ran.Status,
            transcript is null
                ? null
                : new RunTranscript.PhaseTranscript(
                    transcript.Bytes, transcript.Lines, transcript.RemovedAt, transcript.RemovalPolicy,
                    transcript.Head ?? string.Empty, transcript.Tail ?? string.Empty, transcript.OmittedLines),
            ran.Error,
            ran.StartedAt,
            ran.CompletedAt,
            Attempts: (Execution?.Interruptions ?? 0) + 1,
            WasInterrupted: WasInterrupted(ran));
    }

    // ── Acts ──

    private const string CancelDialog = "cancel-group";
    private const string SkipGraceDialog = "skip-grace";

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute>(StringComparer.OrdinalIgnoreCase)
        {
            // Only for a group the server says may be stopped: a link followed later opens nothing rather than a dialog
            // the server would refuse.
            [CancelDialog] = new(PermissionNames.AutomationWorkflowsCancel, () =>
                IsLatestAttempt && Execution is { CanBeCancelled: true } execution && DialogSubject == execution.Id.ToString()
                    ? CancelAsync(execution)
                    : Task.CompletedTask),
            // Only while the grace is being waited out: once it ended there is nothing left to skip.
            [SkipGraceDialog] = new(PermissionNames.AutomationWorkflowsWrite, () =>
                IsLatestAttempt && Execution is { } execution && DialogSubject == execution.Id.ToString()
                && execution.Steps.Cast<IWorkflowStepFields>().Any(step =>
                    step is { Type: WorkflowStepType.AwaitGrace, Status: StepStatus.Waiting })
                    ? SkipGraceAsync(execution)
                    : Task.CompletedTask)
        };

    protected override Task OnParametersSetAsync()
    {
        if (_pickedFor != (Group.Key, OpenStep))
            (_pickedFor, _stepsOpen) = ((Group.Key, OpenStep), false);

        return OpenDialogFromUrlAsync();
    }

    /// <summary>
    /// Sends what the reader decided at the step, for every policy at once. A no for any policy rejects the step, with
    /// the reason the reader typed, and nothing after it happens. Otherwise each agreement is recorded, and the step
    /// passes once every policy has everyone it asks for. Returns whether the server recorded the decision.
    /// </summary>
    private async Task<bool> DecideAsync(string stepKey, StepDecisions decided)
    {
        if (Execution is not { } execution)
            return false;

        _acting = true;

        try
        {
            var comment = decided.RefusesAny ? null : decided.Note;
            var reason = decided.RefusesAny ? decided.Note : null;
            var outcome = IsDestination
                ? MutationOutcome.From(await Orchestrator.DecideDestination.ExecuteAsync(
                    new DecideDestinationInput
                    {
                        GroupExecutionId = execution.Id,
                        Decisions = decided.Decisions,
                        Comment = comment,
                        Reason = reason
                    },
                    ComponentCancellationToken), data => data.DecideDestination)
                : MutationOutcome.From(await Orchestrator.DecideWorkflowStep.ExecuteAsync(
                    new DecideWorkflowStepInput
                    {
                        GroupExecutionId = execution.Id,
                        StepKey = stepKey,
                        Decisions = decided.Decisions,
                        Comment = comment,
                        Reason = reason
                    },
                    ComponentCancellationToken), data => data.DecideWorkflowStep);

            if (!outcome.Succeeded)
            {
                if (outcome.Message is { Length: > 0 } message)
                    Snackbar.Add(message, Severity.Error);

                return false;
            }

            Snackbar.Add(decided.RefusesAny ? "Rejected." : "Approved.", Severity.Success);
            await OnChanged.InvokeAsync();
            return true;
        }
        finally
        {
            _acting = false;
        }
    }

    /// <summary>What a no does at this group, shown beside the reason the form asks for.</summary>
    private string RejectConsequence => IsDestination
        ? "Nothing is deployed here, and nothing after this environment happens."
        : "Nothing is applied. The steps after the policy step do not run.";

    /// <summary>
    /// Asks the group to stop, and says why. It stops at once where nothing runs, and otherwise once its tool has
    /// stopped.
    /// </summary>
    private async Task CancelAsync(IWorkflowExecutionFields execution)
    {
        var dialog = await Dialogs.ShowAsync<ReasonDialog>(
            $"Cancel {LowerFirst(Group.Label)}?",
            new DialogParameters<ReasonDialog>
            {
                { d => d.Message, "Say why, so whoever reads this later knows it was stopped on purpose." },
                {
                    d => d.Consequence,
                    "If a step is running, its tool is interrupted, not killed: it finishes what it has in flight so what it "
                    + "leaves is usable, then stops. If nothing is running, the group ends at once. Whatever was already "
                    + "applied stays in place."
                },
                { d => d.ConfirmLabel, "Cancel the group" },
                { d => d.SuccessMessage, "Cancel requested." },
                {
                    d => d.OnConfirm,
                    async reason => MutationOutcome.From(await Orchestrator.CancelGroupExecution.ExecuteAsync(
                        new CancelGroupExecutionInput { Id = execution.Id, Reason = reason }, ComponentCancellationToken), data => data.CancelGroupExecution)
                }
            },
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true });

        if (await dialog.Result is { Canceled: false })
            await OnChanged.InvokeAsync();
    }

    /// <summary>
    /// Ends the grace before its time, and says why: the audit log keeps the reason. The destroy is planned now, and
    /// decommission policy still judges it.
    /// </summary>
    private async Task SkipGraceAsync(IWorkflowExecutionFields execution)
    {
        var dialog = await Dialogs.ShowAsync<ReasonDialog>(
            "Skip the grace?",
            new DialogParameters<ReasonDialog>
            {
                { d => d.Message, "Say why it need not be waited out. The audit log keeps the reason." },
                {
                    d => d.Consequence,
                    "The destroy is planned now instead of when the grace ends, so there is no more time to cancel the "
                    + "teardown before its plan. Decommission policy still judges the destroy, and asks for the approvals "
                    + "it asks for."
                },
                { d => d.ConfirmLabel, "Skip the grace" },
                { d => d.SuccessMessage, "Grace skipped: the destroy is planned now." },
                {
                    d => d.OnConfirm,
                    async reason => MutationOutcome.From(await Orchestrator.SkipGrace.ExecuteAsync(
                        new SkipGraceInput { Id = execution.Id, Reason = reason }, ComponentCancellationToken), data => data.SkipGrace)
                }
            },
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true });

        if (await dialog.Result is { Canceled: false })
            await OnChanged.InvokeAsync();
    }

    /// <summary>
    /// "Apply slot eu-west" becomes "apply slot eu-west". Only the first letter changes, never a slot's name.
    /// </summary>
    private static string LowerFirst(string label) =>
        label.Length == 0 ? label : char.ToLowerInvariant(label[0]) + label[1..];
}
