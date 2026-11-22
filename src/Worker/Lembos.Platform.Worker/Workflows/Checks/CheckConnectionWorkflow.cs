using System.Linq.Expressions;
using Lembos.Core.Execution;
using Lembos.Platform.Worker.Tools.Execution.Artifacts;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;
using Temporalio.Common;
using Temporalio.Exceptions;
using Temporalio.Workflows;

namespace Lembos.Platform.Worker.Workflows.Checks;

internal static class ConnectionCheckActivityOptions
{
    /// <summary>Short calls that read the attempt and its subject, and end the steps the work does not reach.</summary>
    /// <remarks>
    /// Retried for a few minutes, because nothing else ends these steps. If this bookkeeping gives up, the attempt
    /// stays running, and a running attempt cannot be retried.
    /// </remarks>
    public static readonly ActivityOptions Bookkeeping = new()
    {
        StartToCloseTimeout = TimeSpan.FromMinutes(1),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 10, MaximumInterval = TimeSpan.FromMinutes(1) }
    };

    /// <summary>A step's work, on the fleet that would do the real work.</summary>
    /// <remarks>
    /// Long enough to clone a large repository. Retried only a little, because the activity records whatever the
    /// subject answers. A retry means the activity itself broke (the Orchestrator was unreachable, or the worker died),
    /// not that the subject did.
    /// </remarks>
    public static ActivityOptions Check(string taskQueue) => new()
    {
        TaskQueue = taskQueue,
        StartToCloseTimeout = TimeSpan.FromMinutes(10),
        RetryPolicy = new RetryPolicy { MaximumAttempts = 3 }
    };
}

/// <summary>
/// Runs one attempt of a connection check, each step on the fleet that would have to reach the subject (ADR018).
/// </summary>
/// <remarks>
/// Every step must end, because the attempt ends only once all of them have: done, inactive with the reason the work
/// did not reach it, or failed once its activity's retries are spent. A last sweep ends whatever is still open.
/// </remarks>
[Workflow]
public class CheckConnectionWorkflow
{
    private CheckConnectionContext _context = null!;

    [WorkflowRun]
    public async Task<string> RunAsync(CheckConnectionRequest request)
    {
        var context = await Workflow.ExecuteActivityAsync(
            (ConnectionCheckRouting routing) => routing.RouteAsync(request),
            ConnectionCheckActivityOptions.Bookkeeping);

        // Gone, or ended already: nothing holds a step to report on.
        if (context is null)
            return "The attempt is no longer running.";

        _context = context;

        if (context.TaskQueue is not { } queue)
        {
            var why = context.Unchecked ?? ConnectionCheckReasons.NotChecked;
            await PassAsync(context.Steps, why);
            return why;
        }

        switch (context.SubjectType)
        {
            case CheckSubjects.ExecutionTarget:
                await CheckTargetAsync(queue);
                break;

            case CheckSubjects.Credential:
                await CheckCredentialAsync(queue);
                break;

            case CheckSubjects.BlueprintVersion when context.Blueprint is { } version:
                await CheckVersionAsync(queue, version);
                break;
        }

        await Workflow.ExecuteActivityAsync(
            (WorkflowStepEndings endings) => endings.SettleAsync(
                context.Steps, ConnectionCheckReasons.NotReached, ConnectionCheckReasons.LeftRunning),
            ConnectionCheckActivityOptions.Bookkeeping);

        return "Checked.";
    }

    // ── Subjects ──

    private async Task CheckTargetAsync(string queue)
    {
        var targetId = _context.SubjectId;

        if (_context.Step(CheckKeys.Target, CheckKeys.Probe) is { } probe)
        {
            await RunAsync([probe],
                (ConnectionCheckActivities activities) => activities.ProbeTargetAsync(probe, targetId), queue);
        }
    }

    /// <summary>
    /// Checks who the credential signs in as, then each use it is named for, then the directory. Each is asked whatever
    /// the one before answered, so a refusal at one host still leaves the others checked.
    /// </summary>
    private async Task CheckCredentialAsync(string queue)
    {
        var id = _context.SubjectId;

        if (_context.Step(CheckKeys.Identity, CheckKeys.Probe) is { } identity)
        {
            var verified = await RunAsync([identity],
                (ConnectionCheckActivities activities) => activities.VerifyIdentityAsync(identity, id), queue);

            if (verified.Gone)
            {
                await PassRestAsync(verified);
                return;
            }
        }

        // One activity for every use: the material for all of them is issued, and audited, in one call.
        List<WorkflowStep> uses = [.. _context.Steps.Where(step => CheckKeys.SourceTypeOf(step.GroupKey) is not null)];

        if (uses.Count > 0)
        {
            var presented = await RunAsync(uses,
                (ConnectionCheckActivities activities) => activities.ProbeSourceAccessAsync(uses, id), queue);

            if (presented.Gone)
            {
                await PassRestAsync(presented);
                return;
            }
        }

        if (_context.Step(CheckKeys.Directory, CheckKeys.Probe) is { } directory)
        {
            await RunAsync([directory],
                (ConnectionCheckActivities activities) => activities.ReadDirectoryAsync(directory, id), queue);
        }
    }

    /// <summary>
    /// Fetches a proposed source first, then the version's own artifact and its slot level's, each on its level's
    /// fleet. Records them as one answer: a version is runnable only if each level can be fetched (ADR018).
    /// </summary>
    private async Task CheckVersionAsync(string ownQueue, BlueprintCheckContext version)
    {
        if (!await CheckProposedAsync(version) || _context.Step(CheckKeys.Version, CheckKeys.Fetch) is not { } fetch)
            return;

        var versionId = _context.SubjectId;
        var own = await RunAsync([fetch],
            (ConnectionCheckActivities activities) => activities.FetchAsync(fetch, versionId, false), ownQueue);

        if (own.Gone)
        {
            await PassRestAsync(own);
            return;
        }

        var fetchSlot = _context.Step(CheckKeys.Version, CheckKeys.FetchSlot);
        CheckStepOutcome? slot = null;

        // The slot is fetched only once the version's own artifact is: either missing makes the version unrunnable,
        // and the own artifact's answer is the one its pin is compared against.
        if (fetchSlot is not null)
        {
            slot = ConnectionCheckReasons.SlotNotFetched(own, version.SlotQueue) is { } why
                ? await PassAsync(fetchSlot, why)
                : await RunAsync([fetchSlot],
                    (ConnectionCheckActivities activities) => activities.FetchAsync(fetchSlot, versionId, true),
                    version.SlotQueue!);

            if (slot.Gone)
            {
                await PassRestAsync(slot);
                return;
            }
        }

        var recorded = await RecordAsync(versionId, ownQueue, fetch, own, fetchSlot, slot);

        if (recorded is { Gone: { } gone })
            await PassRestAsync(new CheckStepOutcome(Inactive: gone, Gone: true));
    }

    /// <summary>Fetches a source an author proposed. False when the version is gone: nothing after it runs.</summary>
    private async Task<bool> CheckProposedAsync(BlueprintCheckContext version)
    {
        if (_context.Step(CheckKeys.Candidate, CheckKeys.Fetch) is not { } fetch)
            return true;

        var blueprintId = version.BlueprintId;
        var fetched = version is { Candidate: { } proposed, CandidateQueue: { } queue }
            ? await RunAsync([fetch],
                (ConnectionCheckActivities activities) => activities.FetchProposedAsync(fetch, blueprintId, proposed),
                queue)
            : await PassAsync(fetch, ConnectionCheckReasons.NothingProposed);

        if (!fetched.Gone)
            return true;

        await PassRestAsync(fetched);
        return false;
    }

    /// <summary>
    /// Records what the levels' fetches found, which completes their steps. Null when nothing was fetched, or when the
    /// answer could not be recorded and the fetches were failed instead.
    /// </summary>
    private static async Task<FetchesRecorded?> RecordAsync(
        Guid versionId,
        string ownQueue,
        WorkflowStep fetch,
        CheckStepOutcome own,
        WorkflowStep? fetchSlot,
        CheckStepOutcome? slot)
    {
        if (own.Found is not { } ownFound)
            return null;

        // Without the slot level's answer the version's would be its own artifact's alone, and a version is runnable
        // only if each level can be fetched — so nothing is recorded, and its fetch fails with the slot's.
        if (slot is { Failed: true })
        {
            await FailAsync([fetch], ConnectionCheckReasons.NotRecordedWithoutSlot);
            return null;
        }

        var slotFound = slot?.Found;
        List<WorkflowStep> fetches = fetchSlot is null ? [fetch] : [fetch, fetchSlot];

        try
        {
            return await Workflow.ExecuteActivityAsync(
                (ConnectionCheckActivities activities) =>
                    activities.RecordFetchesAsync(versionId, fetch, ownFound, fetchSlot, slotFound),
                ConnectionCheckActivityOptions.Check(ownQueue));
        }
        catch (ActivityFailureException failure)
        {
            await FailAsync(fetches, WorkflowStepRecorder.Describe(failure));
            return null;
        }
    }

    // ── Steps ──

    /// <summary>Runs steps' work on <paramref name="queue"/>, and fails the steps when its retries are spent.</summary>
    /// <remarks>
    /// The steps are failed here, not in the activity: an activity that failed its step on the first transient error
    /// would waste the retries that might have answered.
    /// </remarks>
    private static async Task<CheckStepOutcome> RunAsync(
        IReadOnlyList<WorkflowStep> steps,
        Expression<Func<ConnectionCheckActivities, Task<CheckStepOutcome>>> work,
        string queue)
    {
        try
        {
            return await Workflow.ExecuteActivityAsync(work, ConnectionCheckActivityOptions.Check(queue));
        }
        catch (ActivityFailureException failure)
        {
            await FailAsync(steps, WorkflowStepRecorder.Describe(failure));
            return CheckStepOutcome.Failure;
        }
    }

    private static async Task<CheckStepOutcome> PassAsync(WorkflowStep step, string reason)
    {
        await PassAsync([step], reason);
        return new CheckStepOutcome(Inactive: reason);
    }

    private static Task PassAsync(IReadOnlyList<WorkflowStep> steps, string reason)
    {
        List<PassedStep> passed = [.. steps.Select(step => new PassedStep(step, reason))];

        return Workflow.ExecuteActivityAsync(
            (WorkflowStepEndings endings) => endings.PassAsync(passed),
            ConnectionCheckActivityOptions.Bookkeeping);
    }

    /// <summary>Ends every step still open once the subject is gone, because nothing is left for them to ask.</summary>
    private Task PassRestAsync(CheckStepOutcome gone) =>
        PassAsync(_context.Steps, gone.Inactive ?? ConnectionCheckReasons.NotChecked);

    private static Task FailAsync(IReadOnlyList<WorkflowStep> steps, string error) =>
        Workflow.ExecuteActivityAsync(
            (WorkflowStepEndings endings) => endings.FailAsync(steps, error),
            ConnectionCheckActivityOptions.Bookkeeping);
}

/// <summary>What one attempt of a check runs, and where.</summary>
/// <param name="Steps">Every step of the attempt, group by group in the order the check laid them out.</param>
/// <param name="TaskQueue">
/// The subject's fleet (for a blueprint version, its own tool's fleet); null when nothing is checked.
/// </param>
/// <param name="Unchecked">Why nothing is checked: the subject is gone, decommissioned or not a checked type.</param>
public sealed record CheckConnectionContext(
    string SubjectType,
    Guid SubjectId,
    IReadOnlyList<WorkflowStep> Steps,
    string? TaskQueue,
    string? Unchecked = null,
    BlueprintCheckContext? Blueprint = null)
{
    public WorkflowStep? Step(string groupKey, string stepKey) =>
        Steps.FirstOrDefault(step => step.GroupKey == groupKey && step.StepKey == stepKey);
}

/// <summary>Where a blueprint version's parts are checked from.</summary>
/// <param name="SlotQueue">The slot level's fleet; null for a version with no slot level.</param>
/// <param name="Candidate">The source an author proposed, while one waits. Its answer is recorded against it.</param>
public sealed record BlueprintCheckContext(
    Guid BlueprintId,
    string? SlotQueue,
    ArtifactCoordinate? Candidate,
    string? CandidateQueue);

/// <summary>What one step's activity resulted in, for the workflow's history. It never holds a credential.</summary>
/// <param name="Found">What a fetch found; null for any other step, and for a fetch that did not run.</param>
/// <param name="Inactive">Why the step did nothing, where it found nothing to do.</param>
/// <param name="Gone">Whether the subject itself is gone, so no step after it has anything to ask.</param>
/// <param name="Failed">Whether the step could not do its work once its retries were spent.</param>
public sealed record CheckStepOutcome(
    ArtifactProbeResult? Found = null,
    string? Inactive = null,
    bool Gone = false,
    bool Failed = false)
{
    public static readonly CheckStepOutcome Done = new();

    public static readonly CheckStepOutcome Failure = new(Failed: true);
}

/// <param name="Gone">Why nothing was recorded, where the version no longer exists.</param>
public sealed record FetchesRecorded(string? Gone);
