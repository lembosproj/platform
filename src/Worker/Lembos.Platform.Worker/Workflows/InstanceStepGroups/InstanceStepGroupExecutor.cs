using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Tools.Helm.Workflows;
using StrawberryShake;

namespace Lembos.Platform.Worker.Workflows.InstanceStepGroups;

/// <summary>
/// The two halves of an instance step group's tool work, for whichever tool does it (ADR012). Each half reads the
/// group, puts back the steps an earlier try left running, prepares the work, and hands it to the tool with the steps
/// it records on.
/// </summary>
/// <remarks>
/// <b>Prepared beside the workspace</b> (<see cref="WorkPreparer"/>), when the work is taken up. So the values the
/// module or chart is called with never pass through the workflow's history, and a try after an interruption reads
/// what is there at that time.
/// <para>
/// <b>Read before every move</b> (ADR007). When an earlier pass already ended a step, a try does that phase again
/// under the next open step. When the half's last step has ended, the try does nothing.
/// </para>
/// </remarks>
internal sealed class InstanceStepGroupExecutor(IOrchestratorInternalClient orchestrator, WorkPreparer preparer)
{
    /// <param name="plan">
    /// The tool's own work. It is handed the step each phase records on, which is null for a step an earlier pass
    /// ended. It returns whether the plan found changes.
    /// </param>
    public async Task<InstanceStepToolOutcome> PlanAsync<TContext>(
        InstanceStepGroupRoute route,
        Func<TContext, Func<string, IStepRecorder?>, CancellationToken, Task<bool>> plan,
        CancellationToken ct)
        where TContext : ToolWorkContext
    {
        var group = await ReadAsync(route, read => read.PlanningSteps, ct);

        if (group is not { IsLeftToPlan: true })
            return InstanceStepToolOutcome.NothingLeftToPlan(group);

        var workspaceStep = group.PlanningSteps.First(key => !group.Step(key)!.Status.IsEnded());

        if (await PrepareAsync<TContext>(route, group, workspaceStep, ct) is not { } prepared)
            return new InstanceStepToolOutcome(StepReasons.NotPrepared);

        var hasChanges = await plan(prepared, key => RecorderIfOpen(route, group, key), ct);

        return new InstanceStepToolOutcome(hasChanges ? "Planned. Nothing was changed." : "Nothing would change.");
    }

    /// <summary>
    /// The apply half's tool work. The changing step changes the instance once the plan made again is the approved one,
    /// and the step after it reads what the instance published.
    /// </summary>
    /// <param name="apply">
    /// The tool's own work. It is handed the changing step (null when the change is done or was skipped), the reading
    /// step, and a function that asks the Orchestrator to start the change for a plan's fingerprint. It returns false
    /// when the Orchestrator refused the change.
    /// </param>
    /// <param name="tearDown">
    /// The tool's own work for a teardown. It is handed the step that destroys or uninstalls, and a function that asks
    /// the Orchestrator to start it. It returns false when the Orchestrator refused the change.
    /// </param>
    public async Task<InstanceStepToolOutcome> ApplyAsync<TContext>(
        InstanceStepGroupRoute route,
        Func<TContext, IStepRecorder?, IStepRecorder, Func<PlannedAgain, CancellationToken, Task<bool>>, CancellationToken,
            Task<bool>> apply,
        Func<TContext, IStepRecorder, Func<PlannedAgain, CancellationToken, Task<bool>>, CancellationToken,
            Task<bool>> tearDown,
        CancellationToken ct)
        where TContext : ToolWorkContext
    {
        var group = await ReadAsync(route, read => read.ApplyingSteps, ct);
        var move = InstanceStepGroupMoveResolver.ApplyMoveOf(group);

        if (move == ApplyHalfMove.Stop)
            return InstanceStepToolOutcome.NothingToApply(group);

        if (group!.IsTeardown)
            return await TearDownAsync(route, group, move, tearDown, ct);

        var (changing, reading) = (group.ChangingStep, group.ReadingStep);
        var changes = move == ApplyHalfMove.Apply;

        if (await PrepareAsync<TContext>(route, group, changes ? changing : reading, ct) is not { } prepared)
            return new InstanceStepToolOutcome(StepReasons.NotPrepared);

        var applied = await apply(
            prepared,
            changes ? Recorder(route, group, changing) : null,
            Recorder(route, group, reading),
            (planned, token) => StartApplyAsync(group, changing, planned, token),
            ct);

        return new InstanceStepToolOutcome(
            !applied ? StepReasons.NotApplied
            : changes ? "Applied, and what the instance published was read."
            : "Nothing needed changing. What the instance published was read.");
    }

    /// <summary>A teardown's apply half: the changing step destroys or uninstalls what is at the instance.</summary>
    /// <remarks>
    /// The tool's work ends at the change. The apply half's workflow asks the Orchestrator to end the instance after
    /// this activity returns. So a change that is done, or was skipped, prepares no workspace.
    /// </remarks>
    private async Task<InstanceStepToolOutcome> TearDownAsync<TContext>(
        InstanceStepGroupRoute route,
        InstanceStepGroupSnapshot group,
        ApplyHalfMove move,
        Func<TContext, IStepRecorder, Func<PlannedAgain, CancellationToken, Task<bool>>, CancellationToken,
            Task<bool>> tearDown,
        CancellationToken ct)
        where TContext : ToolWorkContext
    {
        if (move != ApplyHalfMove.Apply)
            return new InstanceStepToolOutcome(StepReasons.NothingToTakeAway);

        var changing = group.ChangingStep;

        if (await PrepareAsync<TContext>(route, group, changing, ct) is not { } prepared)
            return new InstanceStepToolOutcome(StepReasons.NotPrepared);

        var taken = await tearDown(
            prepared,
            Recorder(route, group, changing),
            (planned, token) => StartApplyAsync(group, changing, planned, token),
            ct);

        return new InstanceStepToolOutcome(
            taken ? "What stood at the instance was taken away." : StepReasons.NotApplied);
    }

    /// <summary>
    /// The group as it is now, after each of its <paramref name="toolSteps"/> that an earlier try left running is put
    /// back.
    /// </summary>
    /// <remarks>
    /// The put-back step's own output is then numbered as a further try. Nothing is put back in a group a person asked
    /// to stop, because its cancel workflow ends the step that ran.
    /// </remarks>
    private async Task<InstanceStepGroupSnapshot?> ReadAsync(
        InstanceStepGroupRoute route,
        Func<InstanceStepGroupSnapshot, IReadOnlyList<string>> toolSteps,
        CancellationToken ct)
    {
        var group = await orchestrator.ReadInstanceStepGroupAsync(route.Request, ct);

        if (group is not { Running: true, IsStopping: false }
            || LeftRunning(group, toolSteps(group)) is not { Count: > 0 } left)
        {
            return group;
        }

        // Left running by a try whose worker died without saying so; one that shut down put its step back itself.
        foreach (var stepKey in left)
        {
            var interrupted = await orchestrator.InterruptWorkflowStep.ExecuteAsync(
                new InterruptWorkflowStepInput { GroupExecutionId = group.GroupExecutionId, StepKey = stepKey }, ct);

            interrupted.EnsureNoErrors(data => data.InterruptWorkflowStep);
        }

        return await orchestrator.ReadInstanceStepGroupAsync(route.Request, ct);
    }

    internal static IReadOnlyList<string> LeftRunning(
        InstanceStepGroupSnapshot group, IReadOnlyList<string> toolSteps) =>
    [
        .. group.Steps
            .Where(step => toolSteps.Contains(step.StepKey) && step.Status == StepStatus.Running)
            .Select(step => step.StepKey)
    ];

    /// <summary>
    /// What the group's tool works from, prepared under <paramref name="workspaceStep"/>, the step that sessions and
    /// state access name. Null when it cannot be prepared, and that step then fails with the reason.
    /// </summary>
    private async Task<TContext?> PrepareAsync<TContext>(
        InstanceStepGroupRoute route, InstanceStepGroupSnapshot group, string workspaceStep, CancellationToken ct)
        where TContext : ToolWorkContext
    {
        var prepared = await preparer.PrepareAsync(
            WorkRequest(group, workspaceStep), token => InputsAsync(group, token), ct);

        if (prepared.Context is TContext context)
            return context;

        await orchestrator.FailStepAsync(
            route.Step(workspaceStep)!, prepared.Refusal ?? StepReasons.OtherTool(group.Tool), ct);

        return null;
    }

    private InstanceStepRecorder Recorder(
        InstanceStepGroupRoute route, InstanceStepGroupSnapshot group, string stepKey) =>
        new(orchestrator, route.Step(stepKey)!, group.Step(stepKey)!.Id, group.Interruptions);

    private InstanceStepRecorder? RecorderIfOpen(
        InstanceStepGroupRoute route, InstanceStepGroupSnapshot group, string stepKey) =>
        group.Step(stepKey) is { } step && !step.Status.IsEnded() ? Recorder(route, group, stepKey) : null;

    /// <summary>
    /// Asks the Orchestrator to start the step that changes the instance for the plan made again, by its fingerprint and
    /// the changes it lists, so that what an interrupted try left can be told from a plan nobody approved.
    /// </summary>
    /// <returns>
    /// Whether the instance may be changed. False when the plan is not the approved one, which fails the step and says
    /// so, or when the step ended in the meantime.
    /// </returns>
    private async Task<bool> StartApplyAsync(
        InstanceStepGroupSnapshot group, string stepKey, PlannedAgain planned, CancellationToken ct)
    {
        var started = await orchestrator.StartApply.ExecuteAsync(
            new StartApplyInput
            {
                GroupExecutionId = group.GroupExecutionId,
                StepKey = stepKey,
                PlannedChanges = planned.Fingerprint,
                Changes = InstanceStepRecorder.ToInput(planned.Changes),
                Omitted = planned.Omitted
            },
            ct);

        started.EnsureNoErrors(data => data.StartApply);

        return started.Data?.StartApply.MayApply ?? false;
    }

    private async Task<WorkInputs?> InputsAsync(InstanceStepGroupSnapshot group, CancellationToken ct)
    {
        var read = await orchestrator.GetInstanceInputs.ExecuteAsync(group.GroupExecutionId, ct);
        read.EnsureNoErrors();

        return read.Data?.InstanceInputs is { } inputs
            ? new WorkInputs(
                inputs.ValuesJson,
                inputs.OutputNames,
                inputs.Unresolved,
                [
                    .. inputs.Extractions.Select(extraction => new ObjectExtraction(
                        extraction.Output,
                        extraction.ApiVersion,
                        extraction.Kind,
                        extraction.Name,
                        extraction.Path,
                        [.. extraction.Segments.Select(segment => new ObjectPathStep(segment.Member, segment.Index))]))
                ])
            : null;
    }

    /// <summary>
    /// What preparation reads of the group: what it was laid out with, and what its first step resolved.
    /// </summary>
    /// <remarks>Only a group that applies may be held for approval (ADR012).</remarks>
    internal static ToolWorkRequest WorkRequest(InstanceStepGroupSnapshot group, string workspaceStep)
    {
        var (fields, resolved) = (group.Group, group.Resolved!);

        if (fields.InstanceId is null)
        {
            throw new InvalidOperationException(
                $"Group execution {group.GroupExecutionId} has no instance, because its destination was not entered.");
        }

        return new ToolWorkRequest(
            new InstanceStepWork(group.GroupExecutionId, workspaceStep),
            fields.Tool,
            resolved.ToolContext,
            resolved.ExecutionTargetId,
            fields.BlueprintVersionId,
            SlotLevel: fields.InstanceType == InstanceType.Slot,
            fields.EnvironmentId,
            fields.EnvironmentVersionId,
            fields.SlotName,
            IsPreview: group.IsPreview || group.IsDriftCheck,
            Destroy: group.IsTeardown,
            InstanceMark.Of(fields.InstanceId.Value, fields.InstanceType),
            group.Imports ?? [],
            group.Redeploys);
    }
}

/// <summary>What an instance step group's tool work came to, for its half's own history.</summary>
/// <param name="Stopped">
/// Whether the group ended, or a person asked it to stop, while the work ran. The half then ends no step itself.
/// Whatever ended the group ended them, or its cancel workflow will.
/// </param>
public sealed record InstanceStepToolOutcome(string Summary, bool Stopped = false)
{
    /// <summary>The plan half found nothing to plan: the group stopped, or its plan already ended.</summary>
    internal static InstanceStepToolOutcome NothingLeftToPlan(InstanceStepGroupSnapshot? group) =>
        StoppedBy(group) ?? new InstanceStepToolOutcome("Nothing was left to plan.");

    /// <summary>The apply half found nothing to do: the group stopped, or its apply half is done.</summary>
    internal static InstanceStepToolOutcome NothingToApply(InstanceStepGroupSnapshot? group) =>
        StoppedBy(group) ?? new InstanceStepToolOutcome(StepReasons.NothingToApply);

    private static InstanceStepToolOutcome? StoppedBy(InstanceStepGroupSnapshot? group) => group switch
    {
        null or { Running: false } => new InstanceStepToolOutcome(StepReasons.Ended, Stopped: true),
        { IsStopping: true } => new InstanceStepToolOutcome(StepReasons.Stopping, Stopped: true),
        _ => null
    };
}
