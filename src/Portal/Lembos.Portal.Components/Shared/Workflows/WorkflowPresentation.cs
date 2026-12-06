using System.Globalization;
using Lembos.Components.Icons;
using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Workflows;

/// <summary>
/// What one group did, as its node in the graph shows it: its status, what kind of work it is, and what it changes.
/// </summary>
/// <param name="Status">Null where the attempt shown has not reached it.</param>
/// <param name="Tool">
/// The tool it works with, whose mark its card shows. Null for a group that no tool works on.
/// </param>
/// <param name="Note">
/// What it waits on, in a word or two, such as "1 of 2" for an approval. Null where it does not wait.
/// </param>
/// <param name="Mark">
/// What a gate not walked yet shows before anything runs. A version's path marks an entry gate that asks something
/// (ADR015). Null draws the gate by its status.
/// </param>
public sealed record GroupWork(
    StepStatus? Status, StepGroupType Type, IChangeCountsFields? Changes, string? Tool = null, string? Note = null,
    GateMark? Mark = null)
{
    /// <summary>
    /// Whether the group is a gate. A gate is drawn as a pill, a checkpoint the work passes, rather than as work.
    /// </summary>
    public bool IsGate => Type is StepGroupType.Gate or StepGroupType.Destination;

    /// <summary>
    /// What the group does, in one or two words, under its node's name: what a level's work is, or what a gate asks.
    /// Null for an entry or exit gate, whose name already says it.
    /// </summary>
    public string? Kind => Type switch
    {
        StepGroupType.Provision => "apply",
        StepGroupType.Preview => "plan",
        StepGroupType.Release => "deploy",
        StepGroupType.Teardown => "tear down",
        StepGroupType.DriftCheck => "drift check",
        StepGroupType.Drain => "empty",
        StepGroupType.Gate => "queue",
        _ => null
    };
}

/// <summary>What an entry gate on a version's path asks of a release, before any release is made (ADR015).</summary>
public enum GateMark
{
    /// <summary>Policies apply there: who has to agree, what each build is checked for.</summary>
    Asks,

    /// <summary>
    /// Every release stops there now: the environment is frozen, releases are suspended, or a policy refuses.
    /// </summary>
    Holds
}

/// <summary>A workflow's status, in the words a list of work uses, with the tone and mark it is drawn in.</summary>
/// <param name="Tone">success, error, warning, info or default.</param>
public sealed record WorkflowStanding(string Text, string Tone, string Icon);

/// <summary>
/// How a workflow's details are drawn: what opens when the address names nothing, how a line of the graph is drawn, and
/// the words for times and changes. The server decides what the workflow is and what its status is (ADR012). This class
/// decides nothing about it.
/// </summary>
public static class WorkflowPresentation
{
    /// <summary>
    /// The group open when the address names none. It is the one the workflow waits on, else one that failed, else one
    /// still running, else the first that works on an instance and did something. That first group is in
    /// <paramref name="environmentId"/> where the workflow has one there, so a release opened on an environment's page
    /// opens what it did there. A level passed over as unchanged opens only where nothing did anything. A check or a
    /// reading opens its first part. Null opens no group, and the graph asks the reader to pick one.
    /// </summary>
    public static string? OpeningGroup(IWorkflowDetailFields workflow, Guid? environmentId = null)
    {
        IReadOnlyList<IWorkflowExecutionFields> executions = workflow.Executions;
        var atInstances = workflow.Groups.OfType<IInstanceStepGroupFields>().ToList();
        var worked = atInstances
            .Where(group => executions.FirstOrDefault(execution => execution.GroupKey == KeyOf(group))?.Status
                is not (null or StepStatus.Inactive or StepStatus.Skipped))
            .ToList();

        return workflow.WaitingOn?.GroupKey
               ?? executions.FirstOrDefault(execution => execution.Status is StepStatus.Failed or StepStatus.Rejected)?.GroupKey
               ?? executions.FirstOrDefault(execution => execution.Status is StepStatus.Running or StepStatus.Waiting)?.GroupKey
               ?? KeyOf(FirstIn(worked, environmentId) ?? FirstIn(atInstances, environmentId))
               ?? (workflow.Type is WorkflowType.CheckConnection or WorkflowType.InspectModule or WorkflowType.InspectChart
                   ? workflow.Groups.Cast<IWorkflowGroupFields>().FirstOrDefault()?.Key
                   : null);
    }

    private static IInstanceStepGroupFields? FirstIn(IReadOnlyList<IInstanceStepGroupFields> groups, Guid? environmentId) =>
        groups.FirstOrDefault(group => group.EnvironmentId == environmentId) ?? groups.FirstOrDefault();

    private static string? KeyOf(IInstanceStepGroupFields? group) => (group as IWorkflowGroupFields)?.Key;

    /// <summary>
    /// The step open in a group when the address names none. It is the one at work — waiting, failed or running — else
    /// where the group was stopped, else the last that succeeded, else the first. So a group opened while it runs
    /// follows its work as the page is read again, and one that ended opens where it ended. A policy step that waits
    /// for approvals opens itself, with its actions. It names the plan it agrees to.
    /// </summary>
    /// <remarks>
    /// The first stopped step, not the last, because the steps a cancel never reached show as cancelled too.
    /// </remarks>
    public static string? OpeningStep(IWorkflowExecutionFields? execution)
    {
        if (execution is null)
            return null;

        IReadOnlyList<IWorkflowStepFields> steps = execution.Steps;

        return (steps.FirstOrDefault(step => step.Status is StepStatus.Waiting or StepStatus.Failed or StepStatus.Rejected or StepStatus.Running)
                ?? steps.FirstOrDefault(step => step.Status is StepStatus.Cancelled or StepStatus.Superseded)
                ?? steps.LastOrDefault(step => step.Status == StepStatus.Succeeded)
                ?? steps.FirstOrDefault())?.StepKey;
    }

    /// <summary>
    /// The status of work, in a list's words: what it waits on while it runs, and what its success means for its type,
    /// such as a preview planned or a release deployed.
    /// </summary>
    /// <param name="answer">
    /// What a check or a reading found. The server works this out. It is shown in place of "Succeeded", since a check
    /// that ran and found its target unreachable has succeeded as work. A drift check that found drift is drawn as
    /// drift, never as a failure.
    /// </param>
    /// <param name="abandoned">
    /// Whether a person gave up the release. The server works this out. It is shown in place of how the attempt ended,
    /// unless the attempt succeeded. The release's groups were cancelled because a person gave it up on purpose. A
    /// group that was at work when the cancel came may end as failed. Either way, what the reader needs to know is that
    /// the release was given up.
    /// </param>
    public static WorkflowStanding Standing(
        WorkflowType type,
        AttemptStatus status,
        WorkflowStepType? waitingOn,
        IWorkflowAnswerFields? answer = null,
        bool abandoned = false) =>
        status switch
        {
            not (AttemptStatus.Running or AttemptStatus.Succeeded) when abandoned =>
                new("Abandoned", "default", LembosIcons.Progress.Cancelled),
            AttemptStatus.Succeeded when answer is { Drifted: true } => new(answer.Text, "warning", LembosIcons.Progress.Drifted),
            AttemptStatus.Succeeded when answer is not null => answer.Passed
                ? new(answer.Text, "success", LembosIcons.Progress.Succeeded)
                : new(answer.Text, "error", LembosIcons.Progress.Failed),
            AttemptStatus.Running => waitingOn switch
            {
                // A policy step waits only for the people it asks to agree.
                WorkflowStepType.EvaluatePolicy => new("Approval needed", "warning", LembosIcons.Progress.AwaitingApproval),
                WorkflowStepType.AwaitEmpty => new("Waiting to empty", "warning", LembosIcons.Progress.Waiting),
                WorkflowStepType.AwaitQueue => new("Queued", "default", LembosIcons.Progress.Queued),
                WorkflowStepType.AwaitGrace => new("Waiting out the grace", "warning", LembosIcons.Progress.Waiting),
                { } => new("Waiting", "warning", LembosIcons.Progress.Waiting),
                null => new("Running", "info", LembosIcons.Progress.Running)
            },
            AttemptStatus.Succeeded => type switch
            {
                WorkflowType.DraftVersionPreview => new("Planned", "success", LembosIcons.Progress.Succeeded),
                WorkflowType.Release => new("Deployed", "success", LembosIcons.Progress.Succeeded),
                WorkflowType.Teardown => new("Torn down", "success", LembosIcons.Progress.Succeeded),
                WorkflowType.Drain => new("Emptied", "success", LembosIcons.Progress.Succeeded),
                _ => new("Succeeded", "success", LembosIcons.Progress.Succeeded)
            },
            AttemptStatus.Failed => new("Failed", "error", LembosIcons.Progress.Failed),
            AttemptStatus.Rejected => new("Rejected", "error", LembosIcons.Progress.Failed),
            AttemptStatus.Cancelled => new("Cancelled", "default", LembosIcons.Progress.Cancelled),
            _ => new("Superseded", "default", LembosIcons.Progress.Skipped)
        };

    /// <summary>
    /// How a row says the person who started the work started it: published a version, released, or asked.
    /// </summary>
    public static string StartedVerb(WorkflowType type, bool buildsVersion) => type switch
    {
        WorkflowType.Release => "Released by",
        WorkflowType.Provision when buildsVersion => "Published by",
        _ => "Asked by"
    };

    /// <summary>What a drift check found, in a few words: "no drift", "2 changed".</summary>
    public static string DriftPhrase(IDriftReportFields drift) => (drift.Drifted.Count + drift.Omitted) switch
    {
        0 => "no drift",
        var found => $"{found.ToString(CultureInfo.InvariantCulture)} changed"
    };

    /// <summary>
    /// What a step found, in a word or two beside its name: a plan's changes, how many approvals policy has of how many
    /// it asked, or that it blocks. Null where it found nothing to say in so few words.
    /// </summary>
    public static string? StepSummary(IWorkflowStepFields? step) => step?.Report switch
    {
        IPlanReportFields { HasChanges: false } or IDiffReportFields { HasChanges: false } => "no changes",
        IPlanReportFields plan => Compact(plan.Add ?? 0, plan.Change ?? 0, plan.Destroy ?? 0),
        IDiffReportFields diff => $"~{diff.ObjectsChanged?.ToString(CultureInfo.InvariantCulture) ?? "?"}",
        IDriftReportFields drift => DriftPhrase(drift),
        IPolicyReportFields { Blocks: true } => "blocks",
        IPolicyReportFields { Approvals: IPolicyApprovalsFields { Owed.Count: > 0 } approvals } =>
            $"{approvals.Owed.Sum(owed => Math.Min(owed.Collected, owed.Required)).ToString(CultureInfo.InvariantCulture)} of "
            + approvals.Owed.Sum(owed => owed.Required).ToString(CultureInfo.InvariantCulture),
        // Every policy that asked was suspended or archived while it waited, so nobody agreed.
        IPolicyReportFields { Approvals: IPolicyApprovalsFields { Owed.Count: 0, Released.Count: > 0 } } => "released",
        // What the server says each policy asks, so a policy judging the work twice is counted once.
        IPolicyReportFields policy when policy.Asks.Sum(asked => asked.Required) is > 0 and var asks =>
            $"asks {asks.ToString(CultureInfo.InvariantCulture)}",
        _ => null
    };

    /// <summary>What a plan would change, in words: "1 to change", "2 to add, 1 to destroy", "no changes".</summary>
    public static string ChangesPhrase(int add, int change, int destroy)
    {
        var parts = new[] { (add, "add"), (change, "change"), (destroy, "destroy") }
            .Where(part => part.Item1 > 0)
            .Select(part => $"{part.Item1.ToString(CultureInfo.InvariantCulture)} to {part.Item2}")
            .ToList();

        return parts.Count == 0 ? "no changes" : string.Join(", ", parts);
    }

    /// <summary>
    /// What an apply or a destroy did, shown after the step. Where every change was done, it uses the plan's words in
    /// the past tense ("7 added, 1 destroyed"). Otherwise it says how far it got ("3 of 7 done, 1 failed, 3 not
    /// reached").
    /// </summary>
    public static string? AppliedPhrase(IReadOnlyList<IAppliedChangeFields> changes)
    {
        if (changes.Count == 0)
            return null;

        var done = changes.Count(change => change.Outcome == ChangeOutcome.Done);

        if (done == changes.Count)
        {
            return string.Join(", ", new[]
                {
                    (ChangeAction.Create, "added"), (ChangeAction.Update, "changed"),
                    (ChangeAction.Replace, "replaced"), (ChangeAction.Delete, "destroyed"),
                    (ChangeAction.Import, "imported")
                }
                .Select(part => (Count: changes.Count(change => change.Action == part.Item1), Word: part.Item2))
                .Where(part => part.Count > 0)
                .Select(part => $"{part.Count.ToString(CultureInfo.InvariantCulture)} {part.Word}"));
        }

        var rest = new[] { ChangeOutcome.Failed, ChangeOutcome.Unfinished, ChangeOutcome.NotReached }
            .Select(outcome => (Count: changes.Count(change => change.Outcome == outcome), Word: OutcomeLabel(outcome)))
            .Where(part => part.Count > 0)
            .Select(part => $"{part.Count.ToString(CultureInfo.InvariantCulture)} {part.Word}");

        return string.Join(", ", [$"{done.ToString(CultureInfo.InvariantCulture)} of {changes.Count.ToString(CultureInfo.InvariantCulture)} done", .. rest]);
    }

    /// <summary>How a change an apply made ended, in one or two words.</summary>
    public static string OutcomeLabel(ChangeOutcome outcome) => outcome switch
    {
        ChangeOutcome.Done => "done",
        ChangeOutcome.Failed => "failed",
        ChangeOutcome.Unfinished => "unfinished",
        _ => "not reached"
    };

    /// <summary>The tone an applied change's result is drawn in: only a failure stands out.</summary>
    public static string OutcomeTone(ChangeOutcome outcome) => outcome switch
    {
        ChangeOutcome.Done => "done",
        ChangeOutcome.Failed => "failed",
        _ => "quiet"
    };

    /// <summary>Only the counts that are not zero, as a plan prints them: <c>+2 ~1</c>.</summary>
    private static string Compact(int add, int change, int destroy)
    {
        var parts = new[] { ('+', add), ('~', change), ('-', destroy) }
            .Where(part => part.Item2 > 0)
            .Select(part => Count(part.Item1, part.Item2))
            .ToList();

        return parts.Count == 0 ? "no changes" : string.Join(" ", parts);
    }

    /// <summary>
    /// Whether a group has passed, so the work after it may go on: it succeeded, or nothing it asks applied.
    /// </summary>
    public static bool HasPassed(StepStatus? status) =>
        status is StepStatus.Succeeded or StepStatus.Inactive or StepStatus.Skipped;

    /// <summary>
    /// How a line of the graph is drawn: walked once the group it leaves has passed, walking while the group it reaches
    /// runs or waits, and plain otherwise. A line from the start is walked once the group it reaches was reached.
    /// </summary>
    public static string? EdgeTone(StepStatus? from, StepStatus? to, bool fromStart)
    {
        if (to is StepStatus.Running or StepStatus.Waiting)
            return "active";

        var walked = fromStart ? to is not null and not StepStatus.Pending : HasPassed(from);

        return walked ? "done" : null;
    }

    /// <summary>The icon a workflow's type is drawn with, on its row and in its header.</summary>
    public static string Icon(WorkflowType type) => type switch
    {
        WorkflowType.Release => LembosIcons.Work.Release,
        WorkflowType.DraftVersionPreview => LembosIcons.Work.Preview,
        WorkflowType.Drain => LembosIcons.Work.Drain,
        WorkflowType.Teardown => LembosIcons.Work.Teardown,
        WorkflowType.DriftCheck => LembosIcons.Work.DriftCheck,
        WorkflowType.CheckConnection => LembosIcons.Work.Check,
        WorkflowType.InspectModule or WorkflowType.InspectChart => LembosIcons.Work.Inspect,
        _ => LembosIcons.Work.Apply
    };

    /// <summary>The tag beside a row's title: what kind of work it is, in one or two words.</summary>
    public static string TypeTag(WorkflowType type) => TypeLabel(type).ToLowerInvariant();

    /// <summary>The mark a group's card shows where no tool works on the group: a drain's wait, or a slot.</summary>
    public static string GroupIcon(StepGroupType? type) => type switch
    {
        // A drain's group does one thing, wait for its slot to empty: the work's door stays on its row.
        StepGroupType.Drain => LembosIcons.Progress.Waiting,
        StepGroupType.Teardown => LembosIcons.Work.Teardown,
        StepGroupType.DriftCheck => LembosIcons.Work.DriftCheck,
        _ => LembosIcons.Slot
    };

    /// <summary>What a type of workflow is called in a filter and beside a row's icon.</summary>
    public static string TypeLabel(WorkflowType type) => type switch
    {
        WorkflowType.Provision => "Apply",
        WorkflowType.DraftVersionPreview => "Preview",
        WorkflowType.Release => "Release",
        WorkflowType.Drain => "Drain",
        WorkflowType.Teardown => "Teardown",
        WorkflowType.DriftCheck => "Drift check",
        WorkflowType.CheckConnection => "Check",
        _ => "Inspect"
    };

    /// <summary>
    /// How long something took, or has been taking: <c>45s</c>, <c>3m 20s</c>, <c>2h 5m</c>, <c>4d 3h</c>.
    /// </summary>
    public static string Took(DateTimeOffset from, DateTimeOffset? to, DateTimeOffset now)
    {
        var elapsed = (to ?? now) - from;

        // Negative where the clocks disagree, which says nothing about the work.
        return elapsed < TimeSpan.Zero ? string.Empty : Took(elapsed);
    }

    /// <summary>
    /// A length of time as <see cref="Took(DateTimeOffset, DateTimeOffset?, DateTimeOffset)"/> says it.
    /// </summary>
    public static string Took(TimeSpan elapsed) =>
        elapsed switch
        {
            { TotalDays: >= 1 } => $"{(int)elapsed.TotalDays}d {elapsed.Hours}h",
            { TotalHours: >= 1 } => $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m",
            { TotalMinutes: >= 1 } => $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds}s",
            _ => $"{(int)elapsed.TotalSeconds}s"
        };

    /// <summary>A count of changes as a reader scans it: <c>+2</c>, <c>~1</c>, <c>-0</c>.</summary>
    public static string Count(char mark, int count) => $"{mark}{count.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>What a planned change does to its resource, as one word.</summary>
    public static string ActionLabel(ChangeAction action) => action switch
    {
        ChangeAction.Create => "create",
        ChangeAction.Update => "update",
        ChangeAction.Delete => "delete",
        ChangeAction.Import => "import",
        _ => "replace"
    };

    /// <summary>The mark a planned change is drawn with, as a plan prints it.</summary>
    public static string ActionMark(ChangeAction action) => action switch
    {
        ChangeAction.Create => "+",
        ChangeAction.Update => "~",
        ChangeAction.Delete => "-",
        ChangeAction.Import => "<=",
        _ => "-/+"
    };

    /// <summary>The tone a planned change is drawn in: what it adds, changes, or takes away.</summary>
    public static string ActionTone(ChangeAction action) => action switch
    {
        ChangeAction.Create => "add",
        ChangeAction.Update or ChangeAction.Import => "change",
        _ => "destroy"
    };

    /// <summary>
    /// A step whose worker went away from it. The step is pending again but has started, and waits to be tried again.
    /// </summary>
    public static bool WaitsToRetry(IWorkflowStepFields step) => step is { Status: StepStatus.Pending, StartedAt: not null };

    /// <summary>
    /// How long until a step that waits to be tried again is tried, counted down: <c>4m 10s</c>. Null where the time
    /// is not known or has passed, as it has once the next worker is starting it.
    /// </summary>
    public static string? RetryIn(IWorkflowStepFields step, DateTimeOffset now) =>
        step.RetryAt is { } due && due > now ? Took(due - now) : null;

    /// <summary>
    /// How long ago the next try of a step that waits to be tried again was due, counted up: <c>8s</c>. The next worker
    /// plans again before the step runs, so the step can stay waiting a little past the time. Null before then, and
    /// where the time is not known.
    /// </summary>
    public static string? RetryDueAgo(IWorkflowStepFields step, DateTimeOffset now) =>
        step.RetryAt is { } due && due <= now ? Took(now - due) : null;

    /// <summary>A date and time as the details print it, in the reader's time zone.</summary>
    public static string When(DateTimeOffset at) =>
        at.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture);

    // ── A preview beside its apply ──

    /// <summary>
    /// What a row says of the other half of its comparison: an apply of the preview of its version, a preview of the
    /// apply that published it. Null while either still has a level to plan.
    /// </summary>
    /// <returns>The text, and its tone: default where they agree, warning where they do not.</returns>
    public static (string Text, string Tone)? Agreement(WorkflowType type, bool? matches) => (type, matches) switch
    {
        (_, null) => null,
        (WorkflowType.DraftVersionPreview, true) => ("matches its apply", "default"),
        (WorkflowType.DraftVersionPreview, false) => ("differs from its apply", "warning"),
        (_, true) => ("matches its preview", "default"),
        _ => ("differs from its preview", "warning")
    };

    /// <summary>What the details say of the comparison, in one sentence, for the apply or the preview open.</summary>
    public static string Compared(WorkflowType type, IPreviewComparisonFields comparison)
    {
        var differing = comparison.Levels.Count(level => level.Matches is false);
        var levels = differing == 1 ? "1 level" : $"{differing.ToString(CultureInfo.InvariantCulture)} levels";

        return (type == WorkflowType.DraftVersionPreview, comparison.Matches) switch
        {
            (true, null) => "Compared with the apply that published this version once both have planned every level.",
            (true, true) => "The apply that published this version planned what this preview did.",
            (true, false) => $"The apply that published this version planned differently at {levels}.",
            (false, null) => "Compared with the preview of this version once both have planned every level.",
            (false, true) => "It planned what the preview of this version did.",
            (false, false) => $"It planned differently from the preview of this version at {levels}."
        };
    }

    /// <summary>How one level compares, in a word or two, with the tone it is drawn in.</summary>
    /// <returns>
    /// The text, and its tone: success where they agree, warning where they do not, default while either still plans.
    /// </returns>
    public static (string Text, string Tone) LevelVerdict(ILevelComparisonFields level) => level switch
    {
        { Matches: null } => ("still planning", "default"),
        { Matches: true, ByResource: true } => ("same changes", "success"),
        { Matches: true } => ("same counts", "success"),
        _ => ("differs", "warning")
    };
}
