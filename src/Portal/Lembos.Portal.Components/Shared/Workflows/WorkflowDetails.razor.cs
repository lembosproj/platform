using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Dialogs;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class WorkflowDetails : LembosComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public Guid WorkflowId { get; set; }

    /// <summary>The attempt shown, from the address. Null for the latest.</summary>
    [Parameter] public int? Attempt { get; set; }

    /// <summary>The group open under the graph, from the address. Null opens the one the workflow points at.</summary>
    [Parameter] public string? Group { get; set; }

    /// <summary>The step open in that group, from the address.</summary>
    [Parameter] public string? Step { get; set; }

    /// <summary>
    /// The subject whose page this is on. Work of another subject — a release into an environment — links to it.
    /// </summary>
    [Parameter] public Guid SubjectId { get; set; }

    /// <summary>
    /// Increased each time the page hears that something about its subject changed. The workflow is then read again.
    /// </summary>
    [Parameter] public int Revision { get; set; }

    /// <summary>Raised once an action was taken here, so the page can read its rows again too.</summary>
    [Parameter] public EventCallback OnChanged { get; set; }

    private IWorkflowDetailFields? _workflow;

    /// <summary>
    /// The preview beside its apply, where the workflow is one of the two. Null for any other work, and while a
    /// comparison cannot be read. The details still show without it.
    /// </summary>
    private IPreviewComparisonFields? _comparison;

    private string? _error;
    private bool _notFound;

    /// <summary>
    /// What a workflow that is no longer kept was, and why it was removed. Null for a workflow that never existed.
    /// </summary>
    private IGetRemovedWorkflow_RemovedWorkflow? _removed;

    /// <summary>
    /// A workflow that is not found may have been removed under retention, and the trail still records that. A link
    /// from a notification or a webhook then reads as removed, not as wrong. This is asked only then, so a page that
    /// finds its workflow asks nothing more.
    /// </summary>
    private async Task<IGetRemovedWorkflow_RemovedWorkflow?> RemovedAsync()
    {
        var result = await Orchestrator.GetRemovedWorkflow.ExecuteAsync(WorkflowId, ComponentCancellationToken);
        return result.IsErrorResult() ? null : result.Data?.RemovedWorkflow;
    }

    /// <summary>The not-found state's heading: what was removed, or that nothing is here.</summary>
    private string NotFoundTitle => _removed is { } removed
        ? $"This {WorkflowPresentation.TypeTag(removed.Type)} is no longer kept"
        : "No such workflow here";

    /// <summary>Why it was removed and when it was made, or that the link may be stale.</summary>
    private string NotFoundDescription => _removed is { } removed
        ? $"{removed.Why} It was made {RelativeTime.Ago(removed.MadeAt)}."
        : "It may belong to something else, or the link may be stale.";
    private bool _acting;

    /// <summary>
    /// What the workflow was last read for: which workflow, which attempt, and the page's revision then.
    /// </summary>
    private (Guid Id, int? Attempt, int Revision)? _readFor;

    // ── The attempts, as one chip that opens them ──

    private bool _attemptsOpen;

    /// <summary>The attempt the chip was last drawn for. Opening another attempt closes the list.</summary>
    private (Guid Workflow, int? Attempt) _attemptFor;

    private void ToggleAttempts() => _attemptsOpen = !_attemptsOpen;

    private void CloseAttempts() => _attemptsOpen = false;

    // ── The graph as a picker, on a narrow screen ──

    private readonly string _graphId = $"wf-graph-{Guid.NewGuid():N}";

    private bool _graphOpen;

    /// <summary>
    /// The workflow and group the picker was last drawn for. Picking another group closes the picker.
    /// </summary>
    private (Guid Workflow, string? Group) _pickedFor;

    private void ToggleGraph() => _graphOpen = !_graphOpen;

    protected override async Task OnParametersSetAsync()
    {
        if (_pickedFor != (WorkflowId, Group))
            (_pickedFor, _graphOpen) = ((WorkflowId, Group), false);

        if (_attemptFor != (WorkflowId, Attempt))
            (_attemptFor, _attemptsOpen) = ((WorkflowId, Attempt), false);

        var asked = (WorkflowId, Attempt, Revision);

        if (_readFor != asked)
        {
            // Another workflow or attempt starts from nothing; a re-read of the same one keeps it on screen meanwhile.
            if (_readFor is not { } before || before.Id != WorkflowId || before.Attempt != Attempt)
                (_workflow, _error, _notFound) = (null, null, false);

            _readFor = asked;
            Follow(WorkflowId);
            await ReadAsync();
        }

        await OpenDialogFromUrlAsync();
    }

    /// <remarks>
    /// The workflow is followed for itself, beside the page's revision. A release's groups announce to the environments
    /// they work in. Without this, a release opened on one environment's page would hear nothing of what it did in the
    /// next.
    /// </remarks>
    protected override Task OnActivitySettledAsync() => ReadAsync();

    private async Task ReadAsync()
    {
        var result = await Orchestrator.GetWorkflowDetails.ExecuteAsync(WorkflowId, Attempt, ComponentCancellationToken);

        if (result.IsErrorResult())
        {
            _error = result.Errors[0].Message;
            return;
        }

        // Set together, so a dialog named in the address never finds the workflow without what it compares.
        var workflow = result.Data?.Workflow;
        var comparison = workflow is null ? null : await ComparedAsync(workflow);
        var removed = workflow is null ? await RemovedAsync() : null;

        _error = null;
        (_workflow, _comparison, _notFound, _removed) = (workflow, comparison, workflow is null, removed);

        if (_workflow is { } read && AtWork(read))
            StartTicking();
        else
            StopTicking();
    }

    /// <summary>
    /// The workflow beside its other half: an apply of an environment version beside the preview of that version, or a
    /// preview beside the apply that published it. Only those two types can have one, so no other type asks.
    /// </summary>
    private async Task<IPreviewComparisonFields?> ComparedAsync(IWorkflowDetailFields workflow)
    {
        if (workflow.Type is not (WorkflowType.Provision or WorkflowType.DraftVersionPreview))
            return null;

        var result = await Orchestrator.GetPreviewComparisons.ExecuteAsync([workflow.Id], ComponentCancellationToken);

        return result.IsErrorResult() ? null : result.Data?.PreviewComparisons?.FirstOrDefault();
    }

    // ── The time of what is running, kept current ──

    /// <summary>
    /// The redraw of the details once a second while a tool is at work, so that its time and the step's time count up.
    /// </summary>
    private CancellationTokenSource? _ticking;

    /// <remarks>
    /// Only while a step runs or waits. The details are read again when the work changes. But nothing redraws them
    /// while a tool keeps working or a person decides, so the time beside the step would stay where it started.
    /// </remarks>
    private static bool AtWork(IWorkflowDetailFields workflow) =>
        workflow.Executions.Cast<IWorkflowExecutionFields>()
            .Any(execution => execution.Steps.Cast<IWorkflowStepFields>()
                .Any(step => step.Status is StepStatus.Running or StepStatus.Waiting
                    || WorkflowPresentation.WaitsToRetry(step)));

    private void StartTicking()
    {
        if (_ticking is not null)
            return;

        // Linked to the component, so the ticking stops when the details go away.
        _ticking = CancellationTokenSource.CreateLinkedTokenSource(ComponentCancellationToken);
        _ = TickAsync(_ticking.Token);
    }

    private async Task TickAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

            while (await timer.WaitForNextTickAsync(ct))
                await InvokeAsync(StateHasChanged);
        }
        catch (OperationCanceledException)
        {
            // Nothing runs any more, or the details went away.
        }
        catch
        {
            // The circuit went away first. Drawing into it throws, and nobody is reading.
        }
    }

    private void StopTicking()
    {
        var ticking = _ticking;
        _ticking = null;

        ticking?.Cancel();
        ticking?.Dispose();
    }

    private async Task ReloadAsync()
    {
        _error = null;
        await ReadAsync();
    }

    private async Task ActedAsync()
    {
        await ReadAsync();
        await OnChanged.InvokeAsync();
    }

    // ── What is open ──

    /// <summary>
    /// The group open: the one the address names, else the one the workflow points at
    /// (<see cref="WorkflowPresentation.OpeningGroup"/>).
    /// </summary>
    private string? OpenGroup =>
        _workflow is not { } workflow
            ? null
            : Group is { Length: > 0 } named && GroupOf(workflow, named) is not null
                ? named
                : WorkflowPresentation.OpeningGroup(workflow, SubjectId);

    /// <summary>
    /// The step open in a group: the one the address names where the address names this group, else the one the group
    /// points at. The address's step belongs to the group it was picked in.
    /// </summary>
    private string? OpenStepOf(IWorkflowDetailFields workflow, string group) =>
        Group == group && Step is { Length: > 0 } named
            ? named
            : WorkflowPresentation.OpeningStep(ExecutionOf(workflow, group)) ?? GroupOf(workflow, group)?.Steps.FirstOrDefault()?.Key;

    private static bool HasSeveralGroups(IWorkflowDetailFields workflow) => workflow.Groups.Count > 1;

    private static IWorkflowGroupFields? GroupOf(IWorkflowDetailFields workflow, string key) =>
        workflow.Groups.Cast<IWorkflowGroupFields>().FirstOrDefault(group => group.Key == key);

    private static IWorkflowExecutionFields? ExecutionOf(IWorkflowDetailFields workflow, string key) =>
        workflow.Executions.Cast<IWorkflowExecutionFields>().FirstOrDefault(execution => execution.GroupKey == key);

    /// <summary>
    /// What each group did in the attempt shown, and what kind of work it is. This is what its node in the graph shows.
    /// </summary>
    private static IReadOnlyDictionary<string, GroupWork> WorkOf(IWorkflowDetailFields workflow)
    {
        var executions = workflow.Executions.Cast<IWorkflowExecutionFields>()
            .GroupBy(execution => execution.GroupKey, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        return workflow.Groups.Cast<IWorkflowGroupFields>()
            .GroupBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group =>
                {
                    var ran = executions.GetValueOrDefault(group.Key);
                    var waiting = ran?.Steps.Cast<IWorkflowStepFields>().FirstOrDefault(step => step.Status == StepStatus.Waiting);
                    var definition = group.First();

                    return new GroupWork(
                        ran?.Status,
                        definition.Type,
                        ran?.Changes as IChangeCountsFields,
                        (definition as IInstanceStepGroupFields)?.Tool.ToString(),
                        waiting is null ? null : WorkflowPresentation.StepSummary(waiting) ?? "waiting");
                },
                StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, string> Labels(IWorkflowDetailFields workflow) =>
        workflow.Groups.Cast<IWorkflowGroupFields>()
            .GroupBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Label, StringComparer.Ordinal);

    private string LabelOf(string groupKey) =>
        _workflow is { } workflow && GroupOf(workflow, groupKey) is { } group ? group.Label : groupKey;

    /// <summary>The status of the attempt shown. For the latest attempt, this is the workflow's status.</summary>
    private static AttemptStatus? AttemptStatusOf(IWorkflowDetailFields workflow) =>
        workflow.Attempts.FirstOrDefault(attempt => attempt.Sequence == workflow.Attempt)?.Status ?? workflow.Status;

    /// <summary>
    /// The attempt shown. Its time counts from its own start and end. Null before there is an attempt.
    /// </summary>
    private static IWorkflowAttemptFields? ShownAttempt(IWorkflowDetailFields workflow) =>
        workflow.Attempts.FirstOrDefault(attempt => attempt.Sequence == workflow.Attempt);

    /// <summary>
    /// Whether the work builds a published version: a version's provision, which its publisher started.
    /// </summary>
    private static bool BuildsVersion(IWorkflowDetailFields workflow) =>
        workflow.Type == WorkflowType.Provision && workflow.VersionTag is not null;

    /// <summary>The version a release ships, or an apply applies, where the title does not already say it.</summary>
    private static string? FromVersion(IWorkflowDetailFields workflow) =>
        workflow is { Type: WorkflowType.Release, VersionTag: { } tag } ? $"from spec version {tag}" : null;

    /// <summary>
    /// What a group is called under the graph: its node's name, such as "eu-west". The box it is drawn in is shown
    /// under the title (<see cref="GroupBox"/>). Beside the title, the group's status would not fit on its line.
    /// </summary>
    private static string GroupTitle(IWorkflowDetailFields workflow, string groupKey) =>
        NodeOf(workflow, groupKey)?.Label ?? GroupOf(workflow, groupKey)?.Label ?? groupKey;

    /// <summary>
    /// The environment box a group is drawn in, such as "northwind/prod", so a slot's name alone never seems to mean
    /// the slots of two environments. Null for a group drawn in no box.
    /// </summary>
    private static string? GroupBox(IWorkflowDetailFields workflow, string groupKey)
    {
        IReadOnlyList<IWorkflowGraphBoxFields> boxes = workflow.Graph.Boxes;
        return NodeOf(workflow, groupKey) is { } node ? boxes.FirstOrDefault(box => box.Key == node.BoxKey)?.Title : null;
    }

    private static IWorkflowGraphNodeFields? NodeOf(IWorkflowDetailFields workflow, string groupKey)
    {
        IReadOnlyList<IWorkflowGraphNodeFields> nodes = workflow.Graph.Nodes;
        return nodes.FirstOrDefault(node => node.GroupKey == groupKey);
    }

    /// <summary>What a drain keeps, or why a teardown was asked for: what the title does not say.</summary>
    private static string? Description(IWorkflowDetailFields workflow) => workflow switch
    {
        IDrainWorkflowFields { KeepsSlot: true } => "The slot is kept once it is empty: it stays drained, and nothing is destroyed.",
        ITeardownWorkflowFields { Reason: { Length: > 0 } reason } => $"Asked for because: {reason}",
        _ => null
    };

    /// <summary>The page of the subject the workflow acts on, where the Portal has one.</summary>
    private static string? SubjectHref(IWorkflowDetailFields workflow) =>
        EntityTypes.All.FirstOrDefault(type => type.TypeName == workflow.SubjectType && type.Built)?.HrefFor(workflow.SubjectId);

    // ── Addresses ──

    /// <summary>
    /// A group open under the graph, with one of its steps open. Null opens the step the group points at.
    /// </summary>
    private string GroupHref(string group, string? step) =>
        Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            [WorkflowLinks.GroupParam] = group,
            [WorkflowLinks.StepParam] = step
        });

    /// <summary>
    /// One attempt, with its group and step chosen again. The same keys may have done different things in that attempt.
    /// </summary>
    private string AttemptHref(int sequence, IWorkflowDetailFields workflow) =>
        Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
        {
            [WorkflowLinks.AttemptParam] = sequence == workflow.Attempts.Max(attempt => attempt.Sequence) ? null : sequence,
            [WorkflowLinks.GroupParam] = null,
            [WorkflowLinks.StepParam] = null
        });

    // ── Acts ──

    private const string AbandonDialog = "abandon-release";

    private const string CompareDialog = "compare-preview";

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute>(StringComparer.OrdinalIgnoreCase)
        {
            // Only for the workflow on screen while the server says it may be abandoned.
            [AbandonDialog] = new(PermissionNames.DeliveryReleasesWrite, () =>
                _workflow is { CanAbandon: true } workflow && DialogSubject == workflow.Id.ToString()
                    ? AbandonAsync(workflow)
                    : Task.CompletedTask),

            // Only for the workflow on screen, where it has a preview or an apply beside it.
            [CompareDialog] = new(PermissionNames.AutomationWorkflowsRead, () =>
                _workflow is { } workflow && _comparison is { } comparison && DialogSubject == workflow.Id.ToString()
                    ? CompareAsync(workflow, comparison)
                    : Task.CompletedTask)
        };

    protected override bool DialogsReady => _workflow is not null;

    /// <summary>
    /// Opens the next attempt. What succeeded is kept. Every group that did not succeed runs again from its first step,
    /// so a plan is made and approved again.
    /// </summary>
    private Task RetryAsync() => RetryAsync(adopt: null, replace: null);

    /// <summary>
    /// Opens the next attempt, which imports what the apply found standing at <paramref name="address"/>. The Next step
    /// offers it only where the server's rule allows it, and a refusal is shown in the server's words.
    /// </summary>
    private Task AdoptAsync(string address) => RetryAsync([address], replace: null);

    /// <summary>Opens the next attempt, which imports what stands at <paramref name="address"/> and replaces it.</summary>
    private Task ReplaceAsync(string address) => RetryAsync(adopt: null, [address]);

    /// <summary>Names the group that found a resource, where the work has several; one group needs no name.</summary>
    private string? NextStepGroup(string groupKey) =>
        _workflow is { } workflow && HasSeveralGroups(workflow) ? GroupTitle(workflow, groupKey) : null;

    /// <summary>
    /// Redeploys the version in force where this drift check found drift, and opens the run. The server's refusal is
    /// shown in its words.
    /// </summary>
    private async Task RedeployAsync(IReadOnlyList<string> adopt)
    {
        if (_workflow is not { NextStep.InstanceId: { } instanceId } workflow)
            return;

        _acting = true;

        try
        {
            var result = await Orchestrator.RedeployInstance.ExecuteAsync(
                new RedeployInstanceInput { InstanceId = instanceId, Adopt = [.. adopt] }, ComponentCancellationToken);

            if (MutationOutcome.From(result, data => data.RedeployInstance) is { Succeeded: false } refused)
                Snackbar.Add(refused.Message ?? "The version could not be redeployed.", Severity.Error);
            else if (result.Data?.RedeployInstance?.Workflow?.Id is { } made && SubjectHref(workflow) is { } subject)
                Navigation.NavigateTo(WorkflowLinks.Workflow(subject, made));
        }
        finally
        {
            _acting = false;
        }
    }

    private async Task RetryAsync(IReadOnlyList<string>? adopt, IReadOnlyList<string>? replace)
    {
        if (_workflow is not { } workflow)
            return;

        _acting = true;

        try
        {
            var outcome = MutationOutcome.From(await Orchestrator.RetryWorkflow.ExecuteAsync(
                new RetryWorkflowInput { Id = workflow.Id, Adopt = adopt?.ToList(), Replace = replace?.ToList() },
                ComponentCancellationToken), data => data.RetryWorkflow);

            if (!outcome.Succeeded)
            {
                if (outcome.Message is { Length: > 0 } message)
                    Snackbar.Add(message, Severity.Error);

                return;
            }

            Snackbar.Add(
                replace is { Count: > 0 }
                    ? "Retrying. The new attempt imports what stands there and replaces it, and its plan shows that for approval."
                    : adopt is { Count: > 0 }
                        ? "Retrying. The new attempt imports what stands there, and its plan shows the import for approval."
                        : "Retrying. A new attempt has started.",
                Severity.Success);

            // The new attempt, with what it picks open.
            SetQueryParams(new Dictionary<string, string?>
            {
                [WorkflowLinks.AttemptParam] = null,
                [WorkflowLinks.GroupParam] = null,
                [WorkflowLinks.StepParam] = null
            });

            await ActedAsync();
        }
        finally
        {
            _acting = false;
        }
    }

    /// <summary>
    /// The preview beside its apply, level by level. Either side opens from the dialog, in place of the one shown, as
    /// the dialog's result. The new address leaves out the dialog, as it leaves out the workflow shown before.
    /// </summary>
    private async Task CompareAsync(IWorkflowDetailFields workflow, IPreviewComparisonFields comparison)
    {
        var dialog = await Dialogs.ShowAsync<PreviewComparisonDialog>(
            "The preview beside its apply",
            new DialogParameters<PreviewComparisonDialog>
            {
                { d => d.Comparison, comparison },
                { d => d.ShownId, workflow.Id }
            },
            new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true, CloseButton = true });

        if (await dialog.Result is { Canceled: false, Data: Guid open })
            NavigateAway(Navigation.GetUriWithQueryParameters(new Dictionary<string, object?>
            {
                [WorkflowLinks.WorkflowParam] = open,
                [WorkflowLinks.AttemptParam] = null,
                [WorkflowLinks.GroupParam] = null,
                [WorkflowLinks.StepParam] = null,
                [DialogParam] = null,
                [DialogSubjectParam] = null
            }));
    }

    /// <summary>Stops every group of the release that has not ended, and says why.</summary>
    private async Task AbandonAsync(IWorkflowDetailFields workflow)
    {
        var dialog = await Dialogs.ShowAsync<ReasonDialog>(
            "Abandon this release?",
            new DialogParameters<ReasonDialog>
            {
                { d => d.Message, "Say why, so whoever reads this release later knows it was stopped on purpose." },
                {
                    d => d.Consequence,
                    "Every group that has not ended is cancelled, and nothing after them happens. What was already deployed "
                    + "stays where it is."
                },
                { d => d.ConfirmLabel, "Abandon" },
                { d => d.SuccessMessage, "Release abandoned." },
                {
                    d => d.OnConfirm,
                    async reason => MutationOutcome.From(await Orchestrator.AbandonRelease.ExecuteAsync(
                        new AbandonReleaseInput { Id = workflow.Id, Reason = reason }, ComponentCancellationToken), data => data.AbandonRelease)
                }
            },
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true });

        if (await dialog.Result is { Canceled: false })
            await ActedAsync();
    }
}
