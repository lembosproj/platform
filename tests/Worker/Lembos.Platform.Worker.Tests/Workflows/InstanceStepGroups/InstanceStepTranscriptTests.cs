using System.Diagnostics.Metrics;
using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Workflows;
using Lembos.Platform.Worker.Workflows.InstanceStepGroups;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Temporalio.Testing;
using static Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups.InstanceStepGroupAnswers;

namespace Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups;

/// <summary>
/// What an instance step group's tool steps send of their work (ADR013): their output under the group's execution and
/// the step's, counted under the group's interruptions, and each step ended by what it reports — or not started at all
/// once a person ended it.
/// </summary>
[TestClass]
public sealed class InstanceStepTranscriptTests
{
    private static readonly InstanceStepGroupRequest Request = new(Guid.CreateVersion7(), 1, Guid.CreateVersion7());
    private static readonly Guid StepExecutionId = Guid.CreateVersion7();

    private static WorkflowStep Step(string key) =>
        new(Request.WorkflowId, Request.Attempt, Request.GroupExecutionId, GroupKey, key);

    /// <summary>The Orchestrator holding the group with its steps standing as given, and the rest pending.</summary>
    private static OrchestratorStandIn Holding(
        BlueprintToolType tool = BlueprintToolType.Terraform, bool isStopping = false, params (string, StepStatus)[] standing) =>
        new OrchestratorStandIn().Answer(
            nameof(IOrchestratorInternalClient.GetInstanceStepGroup),
            () => new GetInstanceStepGroupResult(
                Attempt(Request, Steps(tool, standing), tool, isStopping: isStopping)));

    private static InstanceStepRecorder Recorder(
        OrchestratorStandIn orchestrator, string stepKey, int interruptions = 0) =>
        new(orchestrator.Client, Step(stepKey), StepExecutionId, interruptions);

    private static Task<ToolStepOutcome<string>> Prints(Action<string> relay, StepReport? report, params string[] lines)
    {
        foreach (var line in lines)
            relay(line);

        return Task.FromResult(new ToolStepOutcome<string>("done", string.Join('\n', lines), report));
    }

    /// <summary>
    /// A phase of <paramref name="stepKey"/> run as an activity whose Temporal attempt is
    /// <paramref name="temporalAttempt"/>.
    /// </summary>
    private static async Task<OrchestratorStandIn> RunPhaseAsync(
        string stepKey, int interruptions, int temporalAttempt, StepReport? report = null)
    {
        var orchestrator = Holding(stepKey is StepKeys.Diff or StepKeys.Status ? BlueprintToolType.Helm : BlueprintToolType.Terraform);
        var steps = new ToolStepRecorder(orchestrator.Client, NullLogger.Instance);

        var activity = new ActivityEnvironment { Info = ActivityEnvironment.DefaultInfo with { Attempt = temporalAttempt } };

        await activity.RunAsync(() => steps.PhaseAsync(
            Recorder(orchestrator, stepKey, interruptions),
            (relay, _) => Prints(relay, report, "Initializing the backend..."),
            CancellationToken.None));

        return orchestrator;
    }

    // Why: a step tried again after its worker went away numbered its chunks by Temporal's attempt, which is one again
    // on every redelivery — so they landed on the first try's numbers, and the store, which keeps a chunk once, dropped
    // the retry's beginning.
    [TestMethod]
    [DataRow(0, 1)]
    [DataRow(2, 1)]
    [DataRow(1, 5)]
    public async Task AStepsOutput_IsCountedUnderTheGroupsInterruptions_NeverTemporalsAttempt(int interruptions, int temporalAttempt)
    {
        var orchestrator = await RunPhaseAsync(StepKeys.Init, interruptions, temporalAttempt);

        var chunks = orchestrator.Sent<AppendExecutionLogInput>(nameof(IOrchestratorInternalClient.AppendExecutionLog));

        Assert.IsNotEmpty(chunks);
        Assert.IsTrue(chunks.All(chunk => chunk.Attempt == interruptions + 1), $"Counted under {chunks[0].Attempt}.");
    }

    // Why: the Portal follows a group's live output by its execution, and the store keeps a step's chunks only while
    // that step's execution runs. Output published under anything else reaches nobody and is kept nowhere.
    [TestMethod]
    public async Task AStepsOutput_IsPublishedUnderItsGroup_AndKeptAgainstItsExecution()
    {
        var orchestrator = await RunPhaseAsync(StepKeys.Init, interruptions: 0, temporalAttempt: 1);

        var chunks = orchestrator.Sent<AppendExecutionLogInput>(nameof(IOrchestratorInternalClient.AppendExecutionLog));

        Assert.IsTrue(chunks.All(chunk => chunk.Id == Request.GroupExecutionId && chunk.StepId == StepExecutionId));
    }

    // Why: the store keeps a step's output only once it runs, and seals its transcript as it ends, refusing a chunk
    // after; the last chunks are the lines that say how the step ended.
    [TestMethod]
    public async Task EveryChunkIsSent_AfterTheStepStarts_AndBeforeItEnds()
    {
        var orchestrator = await RunPhaseAsync(StepKeys.Init, interruptions: 0, temporalAttempt: 1);
        var operations = orchestrator.Operations.ToList();
        var started = operations.IndexOf(nameof(IOrchestratorInternalClient.StartWorkflowStep));

        Assert.IsTrue(started >= 0 && started < operations.IndexOf(nameof(IOrchestratorInternalClient.AppendExecutionLog)));
        Assert.AreEqual(nameof(IOrchestratorInternalClient.CompleteWorkflowStep), operations[^1]);
    }

    // Why: an approved apply plans again in the step it then applies in, with a relay per phase. Each relay used to
    // count from one, so the apply's chunks landed on the numbers the new plan's already held — and the store, which
    // keeps a chunk once, would have dropped the apply's beginning.
    [TestMethod]
    public async Task TwoPhasesInOneStep_NumberTheirChunksOnFromEachOther()
    {
        var orchestrator = Holding();
        var steps = new ToolStepRecorder(orchestrator.Client, NullLogger.Instance);
        var apply = Recorder(orchestrator, StepKeys.Apply);

        await steps.PhaseAsync(
            apply, (relay, _) => Prints(relay, null, "Planning..."), CancellationToken.None, close: false);
        await steps.PhaseAsync(
            apply, (relay, _) => Prints(relay, null, "Applying..."), CancellationToken.None, start: false);

        var sequences = orchestrator
            .Sent<AppendExecutionLogInput>(nameof(IOrchestratorInternalClient.AppendExecutionLog))
            .Select(chunk => chunk.Sequence)
            .ToList();

        Assert.IsGreaterThanOrEqualTo(2, sequences.Count);
        Assert.HasCount(
            sequences.Distinct().Count(), sequences, $"A chunk number was used twice: {string.Join(", ", sequences)}");
        Assert.AreEqual(1, sequences[0]);
    }

    // ── What each step costs ──

    /// <summary>The telemetry, and the steps it recorded as <c>fleet/step/outcome</c>, in order, until disposed.</summary>
    private static (ToolStepTelemetry Telemetry, Func<List<string>> Recorded, MeterListener Listener) Listening()
    {
        var meters = new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();
        var telemetry = new ToolStepTelemetry(meters);
        var recorded = new List<string>();
        var listener = new MeterListener();

        listener.InstrumentPublished = (instrument, subscribed) =>
        {
            if (instrument.Meter.Scope == meters && instrument.Name == "lembos.tool.step.duration")
                subscribed.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
        {
            var named = tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value?.ToString());
            recorded.Add($"{named["fleet"]}/{named["step"]}/{named["outcome"]}");
        });
        listener.Start();

        return (telemetry, () => recorded, listener);
    }

    // Why: an approved apply plans again in its step before it applies. Counted per phase, every apply would show
    // twice, and its time would be split between two entries that each look short.
    [TestMethod]
    public async Task AStepWorkedInTwoPhases_IsCountedOnce_WhenItEnds()
    {
        var (telemetry, recorded, listener) = Listening();
        using var _ = listener;
        var orchestrator = Holding();
        var steps = new ToolStepRecorder(orchestrator.Client, NullLogger.Instance, "module", telemetry);
        var apply = Recorder(orchestrator, StepKeys.Apply);

        await steps.PhaseAsync(
            apply, (relay, _) => Prints(relay, null, "Planning..."), CancellationToken.None, close: false);
        Assert.IsEmpty(recorded(), "A step that has not ended is not counted yet.");

        await steps.PhaseAsync(
            apply, (relay, _) => Prints(relay, null, "Applying..."), CancellationToken.None, start: false);

        Assert.AreSequenceEqual(["module/apply/succeeded"], recorded());
    }

    // Why: a dashboard of only the steps that succeeded would show a fleet that never fails.
    [TestMethod]
    public async Task AStepThatFails_IsCountedAsFailed()
    {
        var (telemetry, recorded, listener) = Listening();
        using var _ = listener;
        var orchestrator = Holding(BlueprintToolType.Helm);
        var steps = new ToolStepRecorder(orchestrator.Client, NullLogger.Instance, "helm", telemetry);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => steps.PhaseAsync<string>(
            Recorder(orchestrator, StepKeys.Diff),
            (_, _) => throw new InvalidOperationException("helm diff failed"),
            CancellationToken.None));

        Assert.AreSequenceEqual(["helm/diff/failed"], recorded());
    }

    // ── What each step reports ──

    // Why: a plan's step reports what it found, which is what policy judges and a reader compares, and its fingerprint,
    // which is what the apply half must match. Completed as a step that only finished, it would have no report, and
    // every apply would be refused.
    [TestMethod]
    public async Task APlansStep_EndsWithWhatThePlanFound()
    {
        var orchestrator = await RunPhaseAsync(
            StepKeys.Plan, interruptions: 0, temporalAttempt: 1, new PlanFindings(true, 2, 1, null, "0a1b"));

        var recorded = orchestrator.Sent<RecordPlanInput>(nameof(IOrchestratorInternalClient.RecordPlan));

        Assert.HasCount(1, recorded);
        Assert.AreEqual(StepKeys.Plan, recorded[0].StepKey);
        Assert.IsTrue(recorded[0].HasChanges);
        Assert.AreEqual(2, recorded[0].Add);
        Assert.AreEqual(1, recorded[0].Change);
        Assert.IsNull(recorded[0].Destroy);
        Assert.AreEqual("0a1b", recorded[0].Fingerprint);
        Assert.AreEqual("Initializing the backend...", recorded[0].Output);
        Assert.IsEmpty(orchestrator.Sent<CompleteWorkflowStepInput>(nameof(IOrchestratorInternalClient.CompleteWorkflowStep)));
    }

    // Why: a chart's diff is its plan: what policy judges, what a person approves, and what the upgrade must match.
    [TestMethod]
    public async Task ADiffsStep_EndsWithWhatDiffers()
    {
        var orchestrator = await RunPhaseAsync(
            StepKeys.Diff, interruptions: 0, temporalAttempt: 1, new DiffFindings(true, 3, "9f8e"));

        var recorded = orchestrator.Sent<RecordDiffInput>(nameof(IOrchestratorInternalClient.RecordDiff));

        Assert.HasCount(1, recorded);
        Assert.AreEqual(StepKeys.Diff, recorded[0].StepKey);
        Assert.IsTrue(recorded[0].HasChanges);
        Assert.AreEqual(3, recorded[0].ObjectsChanged);
        Assert.AreEqual("9f8e", recorded[0].Fingerprint);
        Assert.IsEmpty(orchestrator.Sent<CompleteWorkflowStepInput>(nameof(IOrchestratorInternalClient.CompleteWorkflowStep)));
    }

    // Why: the reading step is what records the instance's deployment. A module's outputs go with it, and which of them
    // its author marked sensitive; a chart sends none, because the Orchestrator reads its level's mappings.
    [TestMethod]
    public async Task AReadingStep_EndsWithWhatTheInstancePublished()
    {
        var module = await RunPhaseAsync(
            StepKeys.Outputs,
            interruptions: 0,
            temporalAttempt: 1,
            new OutputFindings("""{"endpoint":"db.invalid"}""", ["password"]));

        var chart = await RunPhaseAsync(StepKeys.Status, interruptions: 0, temporalAttempt: 1, OutputFindings.None);

        var published = module.Sent<RecordOutputsInput>(nameof(IOrchestratorInternalClient.RecordOutputs));
        var installed = chart.Sent<RecordOutputsInput>(nameof(IOrchestratorInternalClient.RecordOutputs));

        Assert.HasCount(1, published);
        Assert.AreEqual(StepKeys.Outputs, published[0].StepKey);
        Assert.AreEqual("""{"endpoint":"db.invalid"}""", published[0].Outputs);
        Assert.AreSequenceEqual(["password"], [.. published[0].SensitiveOutputNames ?? []]);

        Assert.HasCount(1, installed);
        Assert.AreEqual(StepKeys.Status, installed[0].StepKey);
        Assert.IsNull(installed[0].Outputs);
    }

    // ── How a step stops ──

    // Why: a failed step's last lines are the diagnosis. Its reason goes beside the step, and what it printed is kept
    // as its transcript where nothing reached the store while it ran.
    [TestMethod]
    public async Task AFailedStep_SaysWhy_WithWhatItPrinted()
    {
        var orchestrator = Holding();
        var steps = new ToolStepRecorder(orchestrator.Client, NullLogger.Instance);

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => steps.PhaseAsync<string>(
            Recorder(orchestrator, StepKeys.Init),
            (relay, _) =>
            {
                relay("Error: Failed to query available provider packages");
                throw new InvalidOperationException("terraform init failed.\nError: Failed to query available provider packages");
            },
            CancellationToken.None));

        var failed = orchestrator.Sent<FailWorkflowStepInput>(nameof(IOrchestratorInternalClient.FailWorkflowStep));

        Assert.HasCount(1, failed);
        Assert.AreEqual(StepKeys.Init, failed[0].StepKey);
        Assert.Contains("Failed to query available provider packages", failed[0].Output ?? string.Empty);
        Assert.AreEqual(nameof(IOrchestratorInternalClient.FailWorkflowStep), orchestrator.Operations[^1]);
    }

    /// <summary>A phase whose tool a cancel stopped, as the tool's process reports it.</summary>
    private static async Task<OrchestratorStandIn> CancelAsync(bool killed)
    {
        var orchestrator = Holding();
        var steps = new ToolStepRecorder(orchestrator.Client, NullLogger.Instance);
        using var cancel = new CancellationTokenSource();

        await Assert.ThrowsAsync<OperationCanceledException>(() => steps.PhaseAsync<string>(
            Recorder(orchestrator, StepKeys.Plan),
            async (relay, token) =>
            {
                relay("Refreshing state...");
                await cancel.CancelAsync();
                throw new ToolInterruptedException("Refreshing state...\nInterrupt received.", killed, token);
            },
            cancel.Token));

        return orchestrator;
    }

    // Why: a cancel reaching the tool is a person's, carried by the group's cancel workflow. The step that ran ends with
    // what the tool printed, and the group with it; failed, it would read as a fault nobody made.
    [TestMethod]
    public async Task ACancelledTool_EndsTheGroup_WithWhatItPrinted()
    {
        var orchestrator = await CancelAsync(killed: false);

        var cancelled = orchestrator.Sent<MarkGroupCancelledInput>(nameof(IOrchestratorInternalClient.MarkGroupCancelled));

        Assert.HasCount(1, cancelled);
        Assert.AreEqual(Request.GroupExecutionId, cancelled[0].GroupExecutionId);
        Assert.AreEqual(StepKeys.Plan, cancelled[0].StepKey);
        Assert.Contains("Interrupt received.", cancelled[0].Output ?? string.Empty);
        Assert.IsEmpty(orchestrator.Sent<FailWorkflowStepInput>(nameof(IOrchestratorInternalClient.FailWorkflowStep)));
    }

    // Why: a tool killed after its grace period may have left a state behind what was built, or a lock held. Called a
    // cancel, nobody would look.
    [TestMethod]
    public async Task AKilledTool_FailsItsStep_SayingWhatItMayHaveLeft()
    {
        var orchestrator = await CancelAsync(killed: true);

        var failed = orchestrator.Sent<FailWorkflowStepInput>(nameof(IOrchestratorInternalClient.FailWorkflowStep));

        Assert.HasCount(1, failed);
        Assert.AreEqual(StepKeys.Plan, failed[0].StepKey);
        Assert.AreEqual(StepReasons.Killed, failed[0].Error);
        Assert.IsEmpty(orchestrator.Sent<MarkGroupCancelledInput>(nameof(IOrchestratorInternalClient.MarkGroupCancelled)));
    }

    // ── A step ended under the work ──

    private static async Task<(OrchestratorStandIn Orchestrator, bool Worked)> StartAsync(OrchestratorStandIn orchestrator)
    {
        var steps = new ToolStepRecorder(orchestrator.Client, NullLogger.Instance);
        var worked = false;

        await Assert.ThrowsExactlyAsync<StepEndedException>(() => steps.PhaseAsync(
            Recorder(orchestrator, StepKeys.Plan),
            (relay, _) =>
            {
                worked = true;
                return Prints(relay, null, "Planning...");
            },
            CancellationToken.None));

        return (orchestrator, worked);
    }

    // Why: a person ends a group's steps while none runs — a cancel at rest, a rejection — and asks it to stop while one
    // runs. A step started after that would plan, or apply, for nobody; and the bookkeeping, which logs a refused move
    // and goes on, would never have stopped it.
    [TestMethod]
    public async Task AStepAPersonEnded_OrInAGroupAskedToStop_IsNotStarted_AndItsWorkDoesNotRun()
    {
        foreach (var orchestrator in new[]
                 {
                     Holding(standing: [(StepKeys.Plan, StepStatus.Cancelled)]),
                     Holding(isStopping: true, standing: [(StepKeys.Init, StepStatus.Running)])
                 })
        {
            var (_, worked) = await StartAsync(orchestrator);

            Assert.IsFalse(worked);
            Assert.IsFalse(orchestrator.Operations.Contains(nameof(IOrchestratorInternalClient.StartWorkflowStep)));
            Assert.IsFalse(orchestrator.Operations.Contains(nameof(IOrchestratorInternalClient.AppendExecutionLog)));
        }
    }

    // Why: a person can end the step between the read and the start. The Orchestrator then refuses the start, and only
    // reading the step again tells that refusal from any other.
    [TestMethod]
    public async Task AStartRefusedBecauseTheStepEnded_EndsTheWorkQuietly()
    {
        var reads = 0;

        var orchestrator = new OrchestratorStandIn()
            .Answer(
                nameof(IOrchestratorInternalClient.GetInstanceStepGroup),
                () => new GetInstanceStepGroupResult(Attempt(
                    Request,
                    Steps(
                        BlueprintToolType.Terraform,
                        (StepKeys.Plan, ++reads == 1 ? StepStatus.Pending : StepStatus.Cancelled)))))
            .Refuse(nameof(IOrchestratorInternalClient.StartWorkflowStep), "Step 'plan' already ended Cancelled and cannot be started.");

        var (_, worked) = await StartAsync(orchestrator);

        Assert.IsFalse(worked);
        Assert.AreEqual(2, reads);
    }

    // Why: a person cancelling the group, or abandoning its release, changes the group as its step is ended. Taken as a
    // refusal, that end was dropped, the step stayed running, and the half's last sweep failed it, so a release given up
    // read as one that broke.
    [TestMethod]
    public async Task AnEndThatLostARace_IsSentAgain()
    {
        // Given
        var orchestrator = Holding(BlueprintToolType.Helm)
            .LoseRace(nameof(IOrchestratorInternalClient.CompleteWorkflowStep), times: 1);
        var steps = new ToolStepRecorder(orchestrator.Client, NullLogger.Instance);

        // When
        await steps.PhaseAsync(
            Recorder(orchestrator, StepKeys.Status),
            (relay, _) => Prints(relay, null, "Release 'cart-service' is deployed."),
            CancellationToken.None);

        // Then
        Assert.HasCount(2, orchestrator.Sent<CompleteWorkflowStepInput>(nameof(IOrchestratorInternalClient.CompleteWorkflowStep)));
    }

    // Why: a refusal the step's state does not explain is the bookkeeping's to log, as before; the work goes on.
    [TestMethod]
    public async Task AStartRefusedForAnotherReason_DoesNotStopTheWork()
    {
        var orchestrator = Holding()
            .Refuse(nameof(IOrchestratorInternalClient.StartWorkflowStep), "Something else went wrong.");
        var steps = new ToolStepRecorder(orchestrator.Client, NullLogger.Instance);

        var planned = await steps.PhaseAsync(
            Recorder(orchestrator, StepKeys.Plan),
            (relay, _) => Prints(relay, null, "Planning..."),
            CancellationToken.None);

        Assert.AreEqual("done", planned.Value);
    }
}
