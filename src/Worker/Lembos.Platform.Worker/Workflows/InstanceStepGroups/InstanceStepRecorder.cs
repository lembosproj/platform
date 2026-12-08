using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Tools.Execution;
using StrawberryShake;

namespace Lembos.Platform.Worker.Workflows.InstanceStepGroups;

/// <summary>
/// A step of an instance step group's execution, as a tool's work records against it (ADR012, ADR013). Its output is
/// published under the group's execution, which is what a reader watches, and kept against the step's execution in
/// this attempt.
/// </summary>
/// <param name="stepExecutionId">
/// The id of the step's execution in this attempt, which its transcript is kept under.
/// </param>
/// <param name="interruptions">
/// How many times a worker went away mid-step in the group's execution, as it read when this try began.
/// </param>
internal sealed class InstanceStepRecorder(
    IOrchestratorInternalClient orchestrator,
    WorkflowStep step,
    Guid stepExecutionId,
    int interruptions) : IStepRecorder
{
    public Guid LogId => step.GroupExecutionId;

    public Guid StepId => stepExecutionId;

    public string Key => step.StepKey;

    /// <remarks>
    /// One more than the group's interruptions, and never Temporal's attempt. Temporal's attempt starts again at one on
    /// every redelivery. A step tried again after its worker went away would then number its first chunks as the first
    /// try's, and the store, which keeps a chunk only once, would drop them.
    /// </remarks>
    public int Attempt => interruptions + 1;

    /// <remarks>
    /// <b>Read before it is started</b>, and read again when the Orchestrator refuses to start it. A person ends a
    /// group's steps while none runs, and asks it to stop while one does. A step started after that would do its work
    /// for nobody. Either way the work ends there (<see cref="StepEndedException"/>), and changes nothing more.
    /// </remarks>
    public async Task StartAsync(CancellationToken ct)
    {
        if (StepReasons.EndedBefore(await orchestrator.ReadInstanceStepGroupAsync(step, ct), step.StepKey) is { } ended)
            throw new StepEndedException(ended);

        try
        {
            await orchestrator.StartStepAsync(step, ct);
        }
        catch (GraphQLClientException refused) when (!ToolStepRecorder.IsTransport(refused))
        {
            var group = await orchestrator.ReadInstanceStepGroupAsync(step, ct);

            if (StepReasons.EndedBefore(group, step.StepKey) is { } since)
                throw new StepEndedException(since);

            throw;
        }
    }

    /// <remarks>A plan's report is its counts and its fingerprint, not the plan document.</remarks>
    public async Task CompleteAsync(string transcript, StepReport? report, CancellationToken ct)
    {
        _ = report switch
        {
            PlanFindings plan => (await orchestrator.RecordPlan.ExecuteAsync(
                new RecordPlanInput
                {
                    GroupExecutionId = step.GroupExecutionId,
                    StepKey = step.StepKey,
                    HasChanges = plan.HasChanges,
                    Add = plan.Add,
                    Change = plan.Change,
                    Destroy = plan.Destroy,
                    Fingerprint = plan.Fingerprint,
                    Changes = ToInput(plan.Changes),
                    Omitted = plan.Omitted,
                    Output = transcript
                },
                ct)).EnsureNoErrors(data => data.RecordPlan),

            DiffFindings diff => (await orchestrator.RecordDiff.ExecuteAsync(
                new RecordDiffInput
                {
                    GroupExecutionId = step.GroupExecutionId,
                    StepKey = step.StepKey,
                    HasChanges = diff.HasChanges,
                    ObjectsChanged = diff.ObjectsChanged,
                    Fingerprint = diff.Fingerprint,
                    Changes = ToInput(diff.Changes),
                    Omitted = diff.Omitted,
                    Output = transcript
                },
                ct)).EnsureNoErrors(data => data.RecordDiff),

            DriftFindings drift => (await orchestrator.RecordDrift.ExecuteAsync(
                new RecordDriftInput
                {
                    GroupExecutionId = step.GroupExecutionId,
                    StepKey = step.StepKey,
                    Drifted =
                    [
                        .. drift.Drifted.Select(resource => new DriftedResourceInput
                        {
                            Address = resource.Address,
                            Change = resource.Change.ToString(),
                            Attributes = resource.Attributes,
                            Before = resource.Before,
                            After = resource.After,
                            Sensitive = resource.Sensitive,
                            Kubernetes = ToInput(resource.Kubernetes),
                            LeftOut = ToInput(resource.LeftOut)
                        })
                    ],
                    Omitted = drift.Omitted,
                    Unchanged =
                    [
                        .. (drift.Unchanged ?? []).Select(resource => new UnchangedResourceInput
                        {
                            Address = resource.Address,
                            Values = resource.Values,
                            Sensitive = resource.Sensitive,
                            Kubernetes = ToInput(resource.Kubernetes),
                            Before = resource.Before,
                            LeftOut = ToInput(resource.LeftOut)
                        })
                    ],
                    UnchangedOmitted = drift.UnchangedOmitted,
                    Output = transcript
                },
                ct)).EnsureNoErrors(data => data.RecordDrift),

            AppliedFindings applied => await RecordApplyAsync(applied, error: null, transcript, ct),

            OutputFindings published => (await orchestrator.RecordOutputs.ExecuteAsync(
                new RecordOutputsInput
                {
                    GroupExecutionId = step.GroupExecutionId,
                    StepKey = step.StepKey,
                    Outputs = published.Json,
                    SensitiveOutputNames = published.Sensitive,
                    OutputTypes = published.Types?
                        .Select(type => new OutputTypeInput { Name = type.Key, TypeSchema = type.Value })
                        .ToList(),
                    Standing = published.Standing?
                        .Select(resource => new StandingResourceInput
                        {
                            Address = resource.Address,
                            Values = resource.Values,
                            Sensitive = resource.Sensitive,
                            Kubernetes = ToInput(resource.Kubernetes)
                        })
                        .ToList(),
                    StandingOmitted = published.StandingOmitted,
                    Output = transcript
                },
                ct)).EnsureNoErrors(data => data.RecordOutputs),

            _ => (await orchestrator.CompleteWorkflowStep.ExecuteAsync(
                new CompleteWorkflowStepInput
                {
                    GroupExecutionId = step.GroupExecutionId,
                    StepKey = step.StepKey,
                    Output = transcript
                },
                ct)).EnsureNoErrors(data => data.CompleteWorkflowStep)
        };
    }

    /// <remarks>An apply that failed part of the way is recorded with what it did to each resource by then.</remarks>
    public async Task FailAsync(string error, string output, StepReport? report, CancellationToken ct)
    {
        _ = report is AppliedFindings applied
            ? await RecordApplyAsync(applied, error, output, ct)
            : (await orchestrator.FailWorkflowStep.ExecuteAsync(
                new FailWorkflowStepInput
                {
                    GroupExecutionId = step.GroupExecutionId,
                    StepKey = step.StepKey,
                    Error = error,
                    Output = output
                },
                ct)).EnsureNoErrors(data => data.FailWorkflowStep);
    }

    /// <summary>Records what an apply or a destroy did to each resource. With an error, the step failed.</summary>
    private async Task<IOperationResult> RecordApplyAsync(
        AppliedFindings applied, string? error, string output, CancellationToken ct) =>
        (await orchestrator.RecordApply.ExecuteAsync(
            new RecordApplyInput
            {
                GroupExecutionId = step.GroupExecutionId,
                StepKey = step.StepKey,
                Changes = applied.Changes?
                    .Select(change => new AppliedChangeInput
                    {
                        Address = change.Address,
                        Action = change.Action.ToString(),
                        Outcome = change.Outcome.ToString(),
                        Seconds = change.Seconds,
                        Kubernetes = ToInput(change.Kubernetes),
                        Error = change.Error,
                        ExistingId = change.ExistingId
                    })
                    .ToList(),
                Omitted = applied.Omitted,
                Error = error,
                Output = output
            },
            ct)).EnsureNoErrors(data => data.RecordApply);

    /// <remarks>
    /// A cancel that reaches the tool always comes from a person (ADR012). A tool that had to be killed fails its step
    /// instead of cancelling it, because what it left behind is not known and somebody has to look. The cancel workflow
    /// then cancels the steps after it.
    /// </remarks>
    public async Task CancelAsync(string note, string output, bool killed, CancellationToken ct)
    {
        if (killed)
        {
            await FailAsync(StepReasons.Killed, output, report: null, ct);
            return;
        }

        var cancelled = await orchestrator.MarkGroupCancelled.ExecuteAsync(
            new MarkGroupCancelledInput
            {
                GroupExecutionId = step.GroupExecutionId,
                StepKey = step.StepKey,
                Output = output
            },
            ct);

        cancelled.EnsureNoErrors(data => data.MarkGroupCancelled);
    }

    public async Task InterruptAsync(DateTimeOffset retryAt, CancellationToken ct)
    {
        var interrupted = await orchestrator.InterruptWorkflowStep.ExecuteAsync(
            new InterruptWorkflowStepInput
            {
                GroupExecutionId = step.GroupExecutionId,
                StepKey = step.StepKey,
                RetryAt = retryAt
            },
            ct);

        interrupted.EnsureNoErrors(data => data.InterruptWorkflowStep);
    }

    internal static List<PlannedChangeInput>? ToInput(IReadOnlyList<PlannedChange>? changes) =>
        changes?
            .Select(change => new PlannedChangeInput
            {
                Address = change.Address,
                Action = change.Action.ToString(),
                Kubernetes = ToInput(change.Kubernetes)
            })
            .ToList();

    private static List<LeftOutChangeInput>? ToInput(IReadOnlyList<LeftOutChange>? leftOut) =>
        leftOut?.Select(change => new LeftOutChangeInput { Path = change.Path, Rule = change.Rule, ReadOnly = change.ReadOnly }).ToList();

    private static KubernetesObjectInput? ToInput(KubernetesObject? named) =>
        named is null
            ? null
            : new KubernetesObjectInput
            {
                ApiVersion = named.ApiVersion,
                Kind = named.Kind,
                Namespace = named.Namespace,
                Name = named.Name
            };
}
