using System.Collections.Concurrent;
using System.Diagnostics;
using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using StrawberryShake;
using Temporalio.Activities;

namespace Lembos.Platform.Worker.Tools.Execution;

/// <summary>
/// The bookkeeping every tool does on the steps it works, whichever tool is doing the work and whatever it is done for.
/// </summary>
/// <remarks>
/// <b>Written once because getting it wrong is the same mistake in every executor.</b> A step that is never started is
/// a step nobody can watch. A step that is never ended makes finished work look like work still going. A step whose
/// failure was not written down leaves a reader with work that stopped and no reason. None of that is a property of
/// terraform or of helm — it is what watching a step means — and an executor written beside this one would have
/// copied it.
/// <para>
/// What it does <em>not</em> own is which mutation moves a step. That is <see cref="IStepRecorder"/>, the only thing
/// here that varies.
/// </para>
/// <para>
/// Every write is tried again before it is given up on, and after that it is best effort and says so (see
/// <see cref="WriteAsync"/>). The live view is worth less than the tool's work. Failing to record that a phase began
/// costs a reader the transcript. Taking the work down over it costs the infrastructure.
/// </para>
/// </remarks>
/// <param name="fleet">The fleet whose steps these are, for <paramref name="telemetry"/>: <c>module</c> or <c>helm</c>.</param>
/// <param name="telemetry">Where each step's duration and outcome go. None in a test that does not ask.</param>
internal sealed class ToolStepRecorder(
    IOrchestratorInternalClient orchestrator,
    ILogger logger,
    string fleet = "",
    ToolStepTelemetry? telemetry = null)
{
    /// <summary>
    /// Runs one phase between its step's start and its step's end, whichever way it goes.
    /// </summary>
    /// <remarks>
    /// The failure path matters most. The record has to carry what the tool printed before it stopped, because a failed
    /// apply's last hundred lines are the whole diagnosis, and the reason column holds only one of them.
    /// </remarks>
    /// <param name="work">
    /// The phase itself. It is given a callback to send its output to as the output is produced. What it returns is
    /// recorded against the step.
    /// </param>
    /// <param name="start">
    /// Whether this begins the step. False where several pieces of work share one step. The pass that follows an
    /// approval rebuilds a workspace and plans again before it applies, and all three are the apply.
    /// </param>
    /// <param name="close">
    /// Whether this ends the step. False for the same reason, so the transcript of the whole apply is recorded as one,
    /// not as three that overwrite each other.
    /// </param>
    public async Task<ToolStepOutcome<T>> PhaseAsync<T>(
        IStepRecorder step,
        Func<Action<string>, CancellationToken, Task<ToolStepOutcome<T>>> work,
        CancellationToken ct,
        bool start = true,
        bool close = true)
    {
        if (start)
            await StartStepAsync(step, ct);

        // From the step's first phase, so an apply that planned again first counts the whole of its step.
        _began.TryAdd(step.StepId, Stopwatch.GetTimestamp());

        await using var relay = Relay(step);

        ToolStepOutcome<T> result;

        // Every way out flushes the relay before the step is closed. The store seals what it holds when the step
        // closes (ADR013), so a chunk still in flight then would be refused — and those are the last lines, which
        // say how it ended.
        try
        {
            result = await work(relay.Append, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && InterruptionRetry is { } retryAfter)
        {
            // Not cancelled: the worker is going away, or its heartbeat lapsed, and the work is taken up again (ADR012).
            // The step says so rather than reading as somebody's cancel while it waits; what it printed is kept, and
            // the next try's output follows it.
            await FlushAsync(relay, step);
            await RecordStepInterruptedAsync(step, retryAfter);
            Ended(step, "interrupted");
            throw;
        }
        catch (OperationCanceledException stopped) when (ct.IsCancellationRequested)
        {
            // Stopped rather than failed: the work was cancelled, and the phase is closed as cancelled with whatever
            // the tool had printed — which a plain cancellation used to throw away with the process.
            await FlushAsync(relay, step);
            await RecordStepCancelledAsync(step, stopped);
            Ended(step, "cancelled");
            throw;
        }
        catch (Exception failure)
        {
            // Recorded before it is rethrown, so the step says why rather than only that it stopped. Best effort: a
            // step that could not be written down must not turn a failure into a second one.
            await FlushAsync(relay, step);
            await RecordStepFailureAsync(step, failure);
            Ended(step, "failed");
            throw;
        }

        await FlushAsync(relay, step);

        if (close)
        {
            await CompleteStepAsync(step, result.Transcript, result.Report, ct);
            Ended(step, "succeeded");
        }

        return result;
    }

    /// <summary>When each step this pass works began, until it ends.</summary>
    private readonly Dictionary<Guid, long> _began = [];

    private void Ended(IStepRecorder step, string outcome)
    {
        if (_began.Remove(step.StepId, out var began))
            telemetry?.Ended(fleet, step.Key, outcome, Stopwatch.GetElapsedTime(began));
    }

    /// <summary>
    /// Plans again under the step that changes an instance, and changes it in the same step only once the Orchestrator
    /// agrees the new plan is the one that was approved (ADR012).
    /// </summary>
    /// <remarks>
    /// <b>The step is not started here.</b> Starting it is the Orchestrator's answer: it compares the new plan with the
    /// approved one, and starts the step only when they match. A step started first would be running already when it
    /// was asked, and the Orchestrator answers yes to a step that runs.
    /// <para>
    /// <b>What the new plan prints is held, then sent once the step starts.</b> The store keeps a step's output only
    /// while it runs (ADR013), so lines sent before the answer would be lost. A reader who opens the step sees the plan
    /// first, then the change. When the answer is no, the Orchestrator has already ended the step and recorded why, so
    /// nothing more is written to it.
    /// </para>
    /// </remarks>
    /// <param name="planAgain">Plans again. It is given a callback that holds what it prints.</param>
    /// <param name="mayApply">Asks the Orchestrator to start the step for the new plan; false when it refused.</param>
    /// <param name="apply">
    /// Makes the change that the new plan describes. It is given a callback to send its output to.
    /// </param>
    /// <returns>
    /// What the change did. Null when the Orchestrator refused to start the step, and nothing was changed.
    /// </returns>
    public async Task<ToolStepOutcome<TApplied>?> ApplyApprovedPlanAsync<TPlanned, TApplied>(
        IStepRecorder step,
        Func<Action<string>, CancellationToken, Task<ToolStepOutcome<TPlanned>>> planAgain,
        Func<TPlanned, CancellationToken, Task<bool>> mayApply,
        Func<TPlanned, Action<string>, CancellationToken, Task<ToolStepOutcome<TApplied>>> apply,
        CancellationToken ct)
    {
        // A tool's lines arrive on threads of its own, so they are held in a queue those threads can share.
        var held = new ConcurrentQueue<string>();

        var planned = await PhaseAsync(
            step, (_, token) => planAgain(held.Enqueue, token), ct, start: false, close: false);

        if (!await mayApply(planned.Value, ct))
            return null;

        return await PhaseAsync(
            step,
            async (relay, token) =>
            {
                foreach (var line in held)
                    relay(line);

                var applied = await apply(planned.Value, relay, token);

                return applied with { Transcript = $"{planned.Transcript}\n{applied.Transcript}" };
            },
            ct,
            start: false);
    }

    /// <summary>
    /// Writes one fact about a piece of work, trying again before giving up.
    /// </summary>
    /// <remarks>
    /// <b>Three attempts a few seconds apart, then best effort.</b> A write that fails here nearly always fails because
    /// the Orchestrator is being restarted or a connection was reset, and the next attempt succeeds. Every write is
    /// idempotent by state (ADR007), so a retry of a write that did land changes nothing on the Orchestrator's side.
    /// Without the retries, one dropped connection would leave a step still showing as pending while the store filled
    /// with its chunks.
    /// <para>
    /// A refusal is not tried again. When the Orchestrator says no — for example, to a step closed under work that was
    /// cancelled meanwhile — it gives the same answer the second time. So a refusal is logged on the first attempt and
    /// not asked again. The third failure is still best effort. The live view is worth less than the tool's work, and a
    /// step that could not be written down must not turn into failed work. Each attempt gets the caller's token, so
    /// work being torn down with no token still finishes writing why.
    /// </para>
    /// <para>
    /// <b>A lost race is not a refusal.</b> A person who cancels the group, or abandons its release, changes the group
    /// while its step is being ended. The Orchestrator then answers that somebody changed it first, and asking again
    /// succeeds. If that answer were taken as a refusal, the step would stay running and the half's last sweep would
    /// fail it. A release that was given up would then look like one that broke.
    /// </para>
    /// </remarks>
    /// <param name="id">The group's execution the fact is about.</param>
    internal async Task WriteAsync(string what, Guid id, Func<Task> write, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await write();
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (StepEndedException)
            {
                // Not a write that failed: the record found the step already ended, and the work stops here.
                throw;
            }
            catch (GraphQLClientException refused) when (!IsTransport(refused) && !IsLostRace(refused))
            {
                logger.LogWarning(refused, "Could not {What} of {Id}: refused.", what, id);
                return;
            }
            catch (Exception failure) when (attempt < WriteAttempts)
            {
                logger.LogDebug(
                    failure, "Could not {What} of {Id} on attempt {Attempt}; trying again.", what, id, attempt);
                await Task.Delay(WriteRetryDelays[attempt - 1], ct);
            }
            catch (Exception failure)
            {
                logger.LogWarning(
                    failure, "Could not {What} of {Id} after {Attempts} attempts.", what, id, attempt);
                return;
            }
        }
    }

    private const int WriteAttempts = 3;

    private static readonly TimeSpan[] WriteRetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    /// <summary>
    /// Whether the client failed to reach the Orchestrator at all, rather than the Orchestrator answering no.
    /// </summary>
    /// <remarks>
    /// Strawberry Shake reports a connection that dropped as an error carrying the exception, and a GraphQL refusal as
    /// an error without one.
    /// </remarks>
    internal static bool IsTransport(GraphQLClientException failure) =>
        failure.Errors.Any(error => error.Exception is not null);

    /// <summary>
    /// Whether somebody changed the record first. The Orchestrator says that asking again answers this.
    /// </summary>
    internal static bool IsLostRace(GraphQLClientException failure) =>
        failure.Errors.Any(error => error.Code == LostRace);

    /// <summary>The Orchestrator's code for a write that lost a race to another change of the same record.</summary>
    internal const string LostRace = "PRECONDITION_FAILED";

    /// <remarks>
    /// Starting a step that is already running changes nothing on the Orchestrator's side, so a retried activity lands
    /// on the same record.
    /// </remarks>
    public Task StartStepAsync(IStepRecorder step, CancellationToken ct) =>
        WriteAsync("start a step", step.LogId, () => step.StartAsync(ct), ct);

    /// <summary>
    /// Closes a phase, which is what seals the transcript the store kept while it ran.
    /// </summary>
    /// <remarks>
    /// The transcript is what the relay sent (ADR013). What is passed here is the executor's own account of the phase.
    /// The Orchestrator keeps it only where nothing streamed: a phase whose tool prints nothing worth relaying, or a
    /// relay that never got through. So a finished step still says what happened.
    /// </remarks>
    private Task CompleteStepAsync(IStepRecorder step, string transcript, StepReport? report, CancellationToken ct) =>
        WriteAsync(
            "record the transcript",
            step.LogId,
            () => step.CompleteAsync(Truncate(transcript, MaxTranscript), report, ct),
            ct);

    /// <summary>Records why a phase stopped, and what it had printed by then.</summary>
    /// <remarks>
    /// It does not use the work's token. This is the one write that has to happen while the work is being torn down,
    /// and a cancelled token would drop the record of why.
    /// </remarks>
    public Task RecordStepFailureAsync(IStepRecorder step, Exception failure)
    {
        // The exception's message already carries the transcript for a tool failure — the executor composes the two —
        // so the reason and the output are cut from one string rather than from two that could disagree.
        var reason = failure.Message;

        return WriteAsync(
            "record the failure of a step", step.LogId,
            () => step.FailAsync(
                // The reason alone. A step's error is a column of 4,000 characters — it is what a table shows beside
                // the row — and a transcript put there would be refused by the database rather than truncated. What the
                // tool printed goes to the output, which is where a reader looks for it either way.
                FailureReasons.Clean(reason, MaxStepError),
                Truncate(reason, MaxTranscript),
                (failure as FailedStepException)?.Report,
                CancellationToken.None),
            CancellationToken.None);
    }

    /// <summary>Records that a step's work was interrupted while it ran, and when it will be tried again.</summary>
    /// <remarks>
    /// No part of the transcript goes with it. What the step printed is already in the store, and stays there ahead of
    /// the next attempt's output. It is recorded once the tool has stopped. <paramref name="retryAfter"/> is the wait
    /// the workflow takes for this cause (<see cref="ToolInterruption.RetryAfterCancel"/>). The time is counted from
    /// now, and the workflow's wait from when the activity has ended, so the try comes a moment after it.
    /// </remarks>
    public Task RecordStepInterruptedAsync(IStepRecorder step, TimeSpan retryAfter) =>
        WriteAsync(
            "record the interruption of a step", step.LogId,
            () => step.InterruptAsync(DateTimeOffset.UtcNow + retryAfter, CancellationToken.None),
            CancellationToken.None);

    /// <summary>Closes a phase the work's cancellation stopped, with what it had printed by then.</summary>
    /// <remarks>
    /// Written with no token, like a failure. This is the record of the stop itself, made while the work is being torn
    /// down. A cancelled token would drop exactly the transcript that the person who cancelled wants.
    /// </remarks>
    public Task RecordStepCancelledAsync(IStepRecorder step, OperationCanceledException stopped)
    {
        var (note, transcript) = stopped switch
        {
            ToolInterruptedException { Killed: true } killed =>
                ("Cancelled. The tool did not stop within its grace period and was killed.", killed.Transcript),
            ToolInterruptedException interrupted =>
                ("Cancelled. The tool was interrupted and stopped.", interrupted.Transcript),
            _ => ("Cancelled before the tool started.", string.Empty)
        };

        return WriteAsync(
            "record the cancellation of a step", step.LogId,
            () => step.CancelAsync(
                note,
                Truncate(transcript, MaxTranscript),
                killed: stopped is ToolInterruptedException { Killed: true },
                CancellationToken.None),
            CancellationToken.None);
    }

    /// <summary>When the work is tried again, where the token fired for an interruption rather than a cancel.</summary>
    private static TimeSpan? InterruptionRetry =>
        ActivityExecutionContext.HasCurrent
            ? ToolInterruption.RetryAfterCancel(
                ActivityExecutionContext.Current.CancelReason,
                ActivityExecutionContext.Current.Info.StartedTime,
                ActivityExecutionContext.Current.Info.StartToCloseTimeout,
                DateTime.UtcNow)
            : null;

    /// <summary>
    /// The last chunk number that each step's relays have used, so a second phase in the same step goes on from it.
    /// </summary>
    /// <remarks>
    /// Kept per object of this class, and each object serves one activity: every phase that shares a step runs inside
    /// the same activity. When another activity takes a step up again, it counts from one under a new attempt instead.
    /// </remarks>
    private readonly Dictionary<Guid, int> _sequences = [];

    /// <summary>A relay for one phase of one step, closed when the phase ends.</summary>
    /// <remarks>
    /// Built per phase rather than per piece of work. Each step's chunks are numbered on their own, and a reader keeps
    /// them apart. So one relay that spans init, plan and apply would mix three transcripts into one.
    /// </remarks>
    private ExecutionLogRelay Relay(IStepRecorder step) =>
        new(orchestrator, logger, step.LogId, step.StepId, step.Attempt, _sequences.GetValueOrDefault(step.StepId));

    /// <summary>Sends what the relay holds and waits for it, remembering where its numbering got to.</summary>
    private async Task FlushAsync(ExecutionLogRelay relay, IStepRecorder step)
    {
        await relay.DisposeAsync();
        _sequences[step.StepId] = relay.Sequence;
    }

    /// <summary>
    /// Tells Temporal the activity is still alive while the tool runs.
    /// </summary>
    /// <remarks>
    /// <b>Required, not an optimisation.</b> The execute policy sets a one-minute heartbeat timeout. Without
    /// heartbeats, Temporal cancels every step that takes longer than a minute, which is every real plan and every
    /// apply. From the outside, that never looks like a timeout. The cancellation kills terraform part way through, so
    /// the transcript ends on whatever diagnostic it managed to write — a provider that "did not respond", a request
    /// "cancelled". The retry then fails on the state lock that the killed step held. Three failures that look
    /// unrelated have one missing call as their cause.
    /// <para>
    /// Every fifteen seconds rather than once per output line. A plan is quiet for long stretches while it refreshes,
    /// and a heartbeat tied to output would stop exactly when the step is slowest. That is the case the heartbeat
    /// exists to cover.
    /// </para>
    /// <para>
    /// It is also how a cancel arrives: Temporal delivers an activity's cancellation in the reply to a heartbeat, so
    /// the pump is what turns somebody pressing Cancel into the tool being interrupted.
    /// </para>
    /// <para>
    /// <b>Not tied to the activity's token</b>, and that is what lets a cancel be graceful. When the token fires, the
    /// tool is given minutes to stop. A pump that stopped with the token would let the heartbeat lapse while terraform
    /// writes its state, and the activity would time out under it. The pump stops when the work does, however the work
    /// ends.
    /// </para>
    /// </remarks>
    public static async Task<T> HeartbeatingAsync<T>(Func<Task<T>> work)
    {
        using var pump = new CancellationTokenSource();

        var beating = Task.Run(async () =>
        {
            try
            {
                while (!pump.Token.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(15), pump.Token);
                    ActivityExecutionContext.Current.Heartbeat();
                }
            }
            catch (OperationCanceledException)
            {
                // The work finished, which is the ordinary way out of this loop.
            }
        }, CancellationToken.None);

        try
        {
            return await work();
        }
        finally
        {
            await pump.CancelAsync();
            await beating;
        }
    }

    /// <summary>
    /// How much of the executor's own account of a phase is sent when it closes.
    /// </summary>
    /// <remarks>
    /// This is only a fallback. The transcript is what the relay streamed, kept whole (ADR013), and this account is
    /// used only where nothing streamed. So the end of it is enough, because that is where a failure explains itself.
    /// </remarks>
    internal const int MaxTranscript = 64_000;

    /// <summary>
    /// How much of a reason a step's error column holds.
    /// </summary>
    /// <remarks>
    /// The schema caps it at 4,000, and Postgres refuses a longer value rather than trimming it — so a transcript
    /// written here would fail the write that was recording a failure.
    /// </remarks>
    private const int MaxStepError = 3_900;

    /// <summary>
    /// The last <paramref name="limit"/> characters or so, which is where a failure explains itself.
    /// </summary>
    /// <remarks>
    /// Cut back to a line boundary rather than to an exact count. A transcript carries the tool's own SGR escapes —
    /// the platform does not pass <c>-no-color</c> to the commands it streams — and a cut through the middle of one
    /// leaves a fragment that renders as text at the top of what a reader sees.
    /// </remarks>
    public static string Truncate(string text, int limit)
    {
        if (text.Length <= limit)
            return text;

        var tail = text[^limit..];
        var newline = tail.IndexOf('\n');

        return newline >= 0 && newline < tail.Length - 1 ? tail[(newline + 1)..] : tail;
    }
}
