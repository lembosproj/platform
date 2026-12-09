using Lembos.Components.Icons;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;

namespace Lembos.Portal.Components.Tests;

/// <summary>How a workflow's details are drawn: what its steps say, its lines, and the words for how long it took.</summary>
[TestClass]
public class WorkflowPresentationTests
{
    // Why: a list of work says how work stands in its own words. A preview that succeeded planned, a release deployed;
    // "Running" for work whose policy step waits for people to agree would hide that somebody has to act.
    [TestMethod]
    public void HowWorkStands_IsSaidInWordsOfItsKind()
    {
        Assert.AreEqual("Approval needed",
            WorkflowPresentation.Standing(WorkflowType.Provision, AttemptStatus.Running, WorkflowStepType.EvaluatePolicy).Text);
        Assert.AreEqual("Waiting to empty",
            WorkflowPresentation.Standing(WorkflowType.Drain, AttemptStatus.Running, WorkflowStepType.AwaitEmpty).Text);
        Assert.AreEqual("Planned", WorkflowPresentation.Standing(WorkflowType.DraftVersionPreview, AttemptStatus.Succeeded, null).Text);
        Assert.AreEqual("Deployed", WorkflowPresentation.Standing(WorkflowType.Release, AttemptStatus.Succeeded, null).Text);
        Assert.AreEqual("error", WorkflowPresentation.Standing(WorkflowType.Provision, AttemptStatus.Failed, null).Tone);
    }

    // Why: a release a person gave up ends with its groups cancelled. "Cancelled" read as stopped by accident; the server
    // says it was abandoned, and the row and the header say so. A group caught at work as the cancel came can end failed,
    // and "Failed" read as a release that broke rather than one given up.
    [TestMethod]
    public void AnAbandonedRelease_ReadsAsAbandoned_HoweverItsAttemptEnded()
    {
        Assert.AreEqual("Abandoned",
            WorkflowPresentation.Standing(WorkflowType.Release, AttemptStatus.Cancelled, null, abandoned: true).Text);
        Assert.AreEqual("Abandoned",
            WorkflowPresentation.Standing(WorkflowType.Release, AttemptStatus.Failed, null, abandoned: true).Text);
        Assert.AreEqual("Running",
            WorkflowPresentation.Standing(WorkflowType.Release, AttemptStatus.Running, null, abandoned: true).Text);
        Assert.AreEqual("Cancelled", WorkflowPresentation.Standing(WorkflowType.Release, AttemptStatus.Cancelled, null).Text);
    }

    // Why: a check that ran and found its target unreachable has succeeded as work. Its row saying "Succeeded" in green
    // would read as a target that answered; the server's answer is what the row says, in its tone.
    [TestMethod]
    public void ACheckThatEnded_SaysWhatItFound_InItsTone()
    {
        var reachable = WorkflowPresentation.Standing(WorkflowType.CheckConnection, AttemptStatus.Succeeded, null,
            Stub.Of<IWorkflowAnswerFields>(new { Passed = true, Text = "Reachable" }));
        var unauthorized = WorkflowPresentation.Standing(WorkflowType.CheckConnection, AttemptStatus.Succeeded, null,
            Stub.Of<IWorkflowAnswerFields>(new { Passed = false, Text = "Unauthorized: Git sources" }));

        Assert.AreEqual(("Reachable", "success"), (reachable.Text, reachable.Tone));
        Assert.AreEqual(("Unauthorized: Git sources", "error"), (unauthorized.Text, unauthorized.Tone));
        Assert.AreEqual("error", WorkflowPresentation.Standing(WorkflowType.CheckConnection, AttemptStatus.Failed, null).Tone,
            "A check that could not run has no answer, and reads as failed work.");
    }

    // Why: drift is not failure (ADR017). A drift check that found changes did its work; drawn in red with a cross, it
    // reads as a check that broke, and the reader looks for the fault in the check rather than in what stands.
    [TestMethod]
    public void ADriftCheckThatFoundDrift_ReadsAsDrifted_NeverAsFailed()
    {
        var drifted = WorkflowPresentation.Standing(WorkflowType.DriftCheck, AttemptStatus.Succeeded, null,
            Stub.Of<IWorkflowAnswerFields>(new { Passed = false, Drifted = true, Text = "Drifted (1)" }));

        Assert.AreEqual(("Drifted (1)", "warning"), (drifted.Text, drifted.Tone));
        Assert.AreEqual(LembosIcons.Progress.Drifted, drifted.Icon);
    }

    [TestMethod]
    public void WhatAPlanWouldChange_IsSaidInWords()
    {
        Assert.AreEqual("1 to change", WorkflowPresentation.ChangesPhrase(0, 1, 0));
        Assert.AreEqual("2 to add, 1 to destroy", WorkflowPresentation.ChangesPhrase(2, 0, 1));
        Assert.AreEqual("no changes", WorkflowPresentation.ChangesPhrase(0, 0, 0));
    }

    [TestMethod]
    public void ALine_IsWalkedOnceTheGroupItLeavesHasPassed_AndActiveWhileTheOneItReachesRuns()
    {
        Assert.AreEqual("done", WorkflowPresentation.EdgeTone(StepStatus.Inactive, StepStatus.Pending, fromStart: false));
        Assert.AreEqual("active", WorkflowPresentation.EdgeTone(StepStatus.Succeeded, StepStatus.Waiting, fromStart: false));
        Assert.IsNull(WorkflowPresentation.EdgeTone(StepStatus.Failed, null, fromStart: false));
        Assert.AreEqual("done", WorkflowPresentation.EdgeTone(null, StepStatus.Succeeded, fromStart: true));
        Assert.IsNull(WorkflowPresentation.EdgeTone(null, null, fromStart: true));
    }

    [TestMethod]
    public void HowLongItTook_IsSaidInItsLargestUnits()
    {
        var from = new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);

        Assert.AreEqual("45s", WorkflowPresentation.Took(from, from.AddSeconds(45), from));
        Assert.AreEqual("3m 20s", WorkflowPresentation.Took(from, from.AddSeconds(200), from));
        Assert.AreEqual("2h 5m", WorkflowPresentation.Took(from, null, from.AddMinutes(125)));
        Assert.AreEqual("4d 3h", WorkflowPresentation.Took(from, from.AddHours(99), from));
        Assert.AreEqual(string.Empty, WorkflowPresentation.Took(from, from.AddSeconds(-5), from));
    }

    // Why: a group opened while it runs is followed as the page is read again. Opening the plan while the apply ran left
    // the reader on a finished step, and Approve and Reject sit on the waiting policy step alone.
    [TestMethod]
    public void AGroupOpens_OnTheStepAtWork_ElseWhereItStopped_ElseTheLastThatRan()
    {
        Assert.AreEqual("policy", OpeningOf(("plan", StepStatus.Succeeded), ("policy", StepStatus.Waiting), ("apply", StepStatus.Pending)));
        Assert.AreEqual("apply", OpeningOf(("plan", StepStatus.Succeeded), ("policy", StepStatus.Succeeded), ("apply", StepStatus.Running)));
        Assert.AreEqual("apply", OpeningOf(("plan", StepStatus.Succeeded), ("apply", StepStatus.Cancelled), ("outputs", StepStatus.Cancelled)));
        Assert.AreEqual("outputs", OpeningOf(("plan", StepStatus.Succeeded), ("apply", StepStatus.Succeeded), ("outputs", StepStatus.Succeeded)));
        Assert.AreEqual("plan", OpeningOf(("plan", StepStatus.Succeeded), ("policy", StepStatus.Inactive)));
        Assert.AreEqual("resolve", OpeningOf(("resolve", StepStatus.Pending), ("plan", StepStatus.Pending)));
    }

    // Why: an apply and its preview agree resource by resource only where both named every change. Counts that agree say
    // less, and a level that says "same changes" on counts alone would claim more than was compared.
    [TestMethod]
    public void ALevelsVerdict_SaysWhetherItsResourcesOrOnlyItsCountsWereCompared()
    {
        Assert.AreEqual(("same changes", "success"), WorkflowPresentation.LevelVerdict(Level(true, byResource: true)));
        Assert.AreEqual(("same counts", "success"), WorkflowPresentation.LevelVerdict(Level(true, byResource: false)));
        Assert.AreEqual(("differs", "warning"), WorkflowPresentation.LevelVerdict(Level(false, byResource: true)));
        Assert.AreEqual(("still planning", "default"), WorkflowPresentation.LevelVerdict(Level(null, byResource: false)));
    }

    [TestMethod]
    public void AnApply_SaysAtHowManyLevelsItPlannedDifferentlyFromItsPreview()
    {
        var comparison = Stub.Of<IPreviewComparisonFields>(new
        {
            Matches = (bool?)false,
            Levels = Stub.ListFor<IPreviewComparisonFields>(nameof(IPreviewComparisonFields.Levels),
                new { Matches = (bool?)true }, new { Matches = (bool?)false }, new { Matches = (bool?)false })
        });

        Assert.AreEqual(
            "It planned differently from the preview of this version at 2 levels.",
            WorkflowPresentation.Compared(WorkflowType.Provision, comparison));
        Assert.AreEqual(
            "The apply that published this version planned differently at 2 levels.",
            WorkflowPresentation.Compared(WorkflowType.DraftVersionPreview, comparison));
        Assert.AreEqual(("differs from its apply", "warning"), WorkflowPresentation.Agreement(WorkflowType.DraftVersionPreview, false));
        Assert.IsNull(WorkflowPresentation.Agreement(WorkflowType.Provision, null));
    }

    private static ILevelComparisonFields Level(bool? matches, bool byResource) =>
        Stub.Of<ILevelComparisonFields>(new { Matches = matches, ByResource = byResource });

    // Why: the policy step holds its approvals, so the word beside it is how many have agreed while it waits. "asks 2"
    // there would not say whether anyone had agreed yet, and a block must read as one before any count.
    [TestMethod]
    public void APolicyStep_SaysHowManyAgreed_WhereItAsksForPeople_ElseWhatItAsks()
    {
        Assert.AreEqual("1 of 2", WorkflowPresentation.StepSummary(PolicyStep(blocks: false, required: 2, collected: 1)));
        Assert.AreEqual("asks 2", WorkflowPresentation.StepSummary(PolicyStep(blocks: false, required: 2, collected: null)));
        Assert.AreEqual("blocks", WorkflowPresentation.StepSummary(PolicyStep(blocks: true, required: 2, collected: 0)));
    }

    private static readonly Guid Guard = Guid.CreateVersion7();

    /// <param name="collected">How many have agreed, where the step asked for people; null where it was not asked yet.</param>
    private static IWorkflowStepFields PolicyStep(bool blocks, int required, int? collected) =>
        Stub.Of<IWorkflowStepFields>(new
        {
            StepKey = "policy",
            Type = WorkflowStepType.EvaluatePolicy,
            Status = collected is null ? StepStatus.Running : StepStatus.Waiting,
            Report = Stub.ForShape<IWorkflowStepFields, IPolicyReportFields>(nameof(IWorkflowStepFields.Report), new
            {
                Type = WorkflowStepType.EvaluatePolicy,
                Checkpoints = (IReadOnlyList<PolicyEvaluationPhase>)[PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy],
                Blocks = blocks,
                // One policy judging twice: what it asks is counted once, from the server's list.
                Verdicts = Stub.ListFor<IPolicyReportFields>(nameof(IPolicyReportFields.Verdicts),
                    new { PolicyId = Guard, RequiresApproval = true, RequiredApprovals = required },
                    new { PolicyId = Guard, RequiresApproval = true, RequiredApprovals = 1 }),
                Asks = Stub.ListFor<IPolicyReportFields>(nameof(IPolicyReportFields.Asks),
                    new { PolicyId = Guard, PolicyName = "lembos/production-release-guard", Required = required }),
                Approvals = collected is { } agreed
                    ? Stub.For<IPolicyReportFields>(nameof(IPolicyReportFields.Approvals), new
                    {
                        Owed = Stub.ListFor<IPolicyApprovalsFields>(nameof(IPolicyApprovalsFields.Owed),
                            new { PolicyId = Guard, Required = required, Collected = agreed, Outstanding = required - agreed })
                    })
                    : null
            })
        });

    private static string? OpeningOf(params (string Key, StepStatus Status)[] steps) =>
        WorkflowPresentation.OpeningStep(Stub.Of<IWorkflowExecutionFields>(new
        {
            Steps = Stub.ListFor<IWorkflowExecutionFields>(nameof(IWorkflowExecutionFields.Steps),
                [.. steps.Select(step => (object)new { StepKey = step.Key, step.Status })])
        }));
}
