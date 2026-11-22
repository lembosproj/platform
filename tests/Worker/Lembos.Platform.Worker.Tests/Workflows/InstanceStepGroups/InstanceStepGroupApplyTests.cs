using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Tools.Execution;
using Lembos.Platform.Worker.Workflows;
using Lembos.Platform.Worker.Workflows.InstanceStepGroups;
using Microsoft.Extensions.Logging.Abstractions;
using static Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups.InstanceStepGroupAnswers;
using static Lembos.Platform.Worker.Workflows.InstanceStepGroups.InstanceStepGroupMoveResolver;

namespace Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups;

/// <summary>
/// What an instance step group's apply half does with the group it finds, and how it changes an instance only with the
/// approved plan (ADR012).
/// </summary>
/// <remarks>
/// The apply half is the only work that changes an instance, so a wrong decision here is a change nobody approved: a
/// plan applied though the Orchestrator refused it, or a step worked after a person ended it.
/// </remarks>
[TestClass]
public sealed class InstanceStepGroupApplyTests
{
    private static readonly InstanceStepGroupRequest Request = new(Guid.CreateVersion7(), 1, Guid.CreateVersion7());

    private static InstanceStepGroupSnapshot? Approved(
        BlueprintToolType tool, StepStatus changing, StepStatus policy = StepStatus.Succeeded, bool isStopping = false,
        AttemptStatus attempt = AttemptStatus.Running, StepStatus reading = StepStatus.Pending) =>
        Read(
            Request,
            Steps(
                tool,
                (StepKeys.Resolve, StepStatus.Succeeded),
                (StepKeys.Init, StepStatus.Succeeded),
                (StepKeys.PlanningStepOf(tool), StepStatus.Succeeded),
                (StepKeys.Policy, policy),
                (StepKeys.ChangingStepOf(tool), changing),
                (StepKeys.ReadingStepOf(tool), reading)),
            tool,
            attempt: attempt,
            isStopping: isStopping);

    // ── What the half does ──

    // Why: a plan that changes nothing has its apply skipped by the Orchestrator, and what stands there is still
    // recorded by reading it. A half that stopped at the skipped step would leave the instance's deployment unrecorded.
    [TestMethod]
    [DataRow(nameof(BlueprintToolType.Terraform))]
    [DataRow(nameof(BlueprintToolType.Helm))]
    public void AChangeThatWasSkipped_GoesStraightToReading(string toolName)
    {
        var tool = Enum.Parse<BlueprintToolType>(toolName);

        Assert.AreEqual(ApplyHalfMove.Read, ApplyMoveOf(Approved(tool, StepStatus.Skipped, StepStatus.Skipped)));
        Assert.AreEqual(ApplyHalfMove.Read, ApplyMoveOf(Approved(tool, StepStatus.Succeeded)));
    }

    // Why: a change left running was cut short by its worker going away; the half puts it back and applies again,
    // and the Orchestrator matches the new plan with the approved one before it starts the step again.
    [TestMethod]
    [DataRow(nameof(StepStatus.Pending))]
    [DataRow(nameof(StepStatus.Running))]
    public void AChangeNotYetDone_IsAppliedBeforeItIsRead(string changing)
    {
        Assert.AreEqual(
            ApplyHalfMove.Apply,
            ApplyMoveOf(Approved(BlueprintToolType.Terraform, Enum.Parse<StepStatus>(changing))));
    }

    // Why: the trigger starts the half when the policy step passes, and a redelivered or early start must not apply a
    // plan policy blocked, or one still waiting for the people it asked to agree.
    [TestMethod]
    [DataRow(nameof(StepStatus.Waiting))]
    [DataRow(nameof(StepStatus.Pending))]
    [DataRow(nameof(StepStatus.Rejected))]
    [DataRow(nameof(StepStatus.Failed))]
    public void APolicyStepThatHasNotPassed_StopsTheHalf(string policy)
    {
        Assert.AreEqual(
            ApplyHalfMove.Stop,
            ApplyMoveOf(
                Approved(BlueprintToolType.Terraform, StepStatus.Pending, Enum.Parse<StepStatus>(policy))));
    }

    // Why: a policy step nothing applies to ends inactive, and one asking nobody ends passed. Either way nobody has to
    // agree, so the half applies; stopping there would leave the plan waiting for an approval nobody is asked for.
    [TestMethod]
    [DataRow(nameof(StepStatus.Succeeded))]
    [DataRow(nameof(StepStatus.Inactive))]
    public void APolicyStepThatPassed_LetsTheHalfApply(string policy)
    {
        Assert.AreEqual(
            ApplyHalfMove.Apply,
            ApplyMoveOf(
                Approved(BlueprintToolType.Terraform, StepStatus.Pending, Enum.Parse<StepStatus>(policy))));
    }

    // Why: a person who asked the group to stop, or an attempt that ended, wants nothing more changed.
    [TestMethod]
    public void AGroupAskedToStop_OrEnded_StopsTheHalf()
    {
        Assert.AreEqual(
            ApplyHalfMove.Stop,
            ApplyMoveOf(Approved(BlueprintToolType.Terraform, StepStatus.Pending, isStopping: true)));
        Assert.AreEqual(
            ApplyHalfMove.Stop,
            ApplyMoveOf(Approved(BlueprintToolType.Helm, StepStatus.Pending, attempt: AttemptStatus.Failed)));
        Assert.AreEqual(ApplyHalfMove.Stop, ApplyMoveOf(null));
    }

    // Why: a step that already ended — a change refused or failed, a reading done, a group a person cancelled at rest —
    // is never worked again; worked, it would be refused, or would change the instance a second time.
    [TestMethod]
    [DataRow(nameof(StepStatus.Failed), nameof(StepStatus.Pending))]
    [DataRow(nameof(StepStatus.Cancelled), nameof(StepStatus.Cancelled))]
    [DataRow(nameof(StepStatus.Succeeded), nameof(StepStatus.Succeeded))]
    [DataRow(nameof(StepStatus.Skipped), nameof(StepStatus.Failed))]
    public void AStepThatAlreadyEnded_StopsTheHalf(string changing, string reading)
    {
        Assert.AreEqual(
            ApplyHalfMove.Stop,
            ApplyMoveOf(Approved(
                BlueprintToolType.Terraform, Enum.Parse<StepStatus>(changing), reading: Enum.Parse<StepStatus>(reading))));
    }

    // ── Applying only the approved plan ──

    private static readonly Guid StepExecutionId = Guid.CreateVersion7();

    private static InstanceStepRecorder Changing(OrchestratorStandIn orchestrator) =>
        new(
            orchestrator.Client,
            new WorkflowStep(Request.WorkflowId, Request.Attempt, Request.GroupExecutionId, GroupKey, StepKeys.Apply),
            StepExecutionId,
            interruptions: 0);

    private static Task<ToolStepOutcome<string>> PlanAgainAsync(Action<string> hold)
    {
        hold("Terraform will perform the following actions:");
        hold("Plan: 1 to add, 0 to change, 0 to destroy.");

        return Task.FromResult(new ToolStepOutcome<string>("fingerprint-of-the-new-plan", "planned"));
    }

    // Why: the Orchestrator answers no when the plan made again is not the approved one, and has failed the step saying
    // so. Applying anyway would change the instance with a plan nobody agreed to; ending the step again would be
    // refused.
    [TestMethod]
    public async Task ARefusedApply_ChangesNothing_AndEndsNoStep()
    {
        var orchestrator = new OrchestratorStandIn();
        var steps = new ToolStepRecorder(orchestrator.Client, NullLogger.Instance);
        var applied = false;
        string? asked = null;

        var result = await steps.ApplyApprovedPlanAsync(
            Changing(orchestrator),
            (hold, _) => PlanAgainAsync(hold),
            (fingerprint, _) =>
            {
                asked = fingerprint;
                return Task.FromResult(false);
            },
            (_, _, _) =>
            {
                applied = true;
                return Task.FromResult(new ToolStepOutcome<string>("applied", "applied"));
            },
            CancellationToken.None);

        Assert.IsNull(result);
        Assert.IsFalse(applied);
        Assert.AreEqual("fingerprint-of-the-new-plan", asked);
        Assert.IsFalse(orchestrator.Operations.Any(operation => operation is
            nameof(IOrchestratorInternalClient.StartWorkflowStep)
            or nameof(IOrchestratorInternalClient.CompleteWorkflowStep)
            or nameof(IOrchestratorInternalClient.FailWorkflowStep)
            or nameof(IOrchestratorInternalClient.MarkGroupCancelled)));
        Assert.IsTrue(orchestrator.Sent<AppendExecutionLogInput>(nameof(IOrchestratorInternalClient.AppendExecutionLog))
            .All(chunk => chunk.Text.Length == 0), "Nothing the new plan printed reaches a step that never started.");
    }

    // Why: the Orchestrator starts the step only when the plan matches, and answers yes to a step already running. A
    // step the worker started itself would always be let through, and the store keeps a step's output only while it
    // runs: the plan printed before the answer has to be sent after it, ahead of the change.
    [TestMethod]
    public async Task AnApprovedApply_SendsThePlanAheadOfTheChange_InAStepTheOrchestratorStarted()
    {
        var orchestrator = new OrchestratorStandIn();
        var steps = new ToolStepRecorder(orchestrator.Client, NullLogger.Instance);

        var result = await steps.ApplyApprovedPlanAsync(
            Changing(orchestrator),
            (hold, _) => PlanAgainAsync(hold),
            (_, _) => Task.FromResult(true),
            (_, relay, _) =>
            {
                relay("Apply complete! Resources: 1 added, 0 changed, 0 destroyed.");
                return Task.FromResult(new ToolStepOutcome<string>("applied", "Apply complete!"));
            },
            CancellationToken.None);

        var printed = string.Concat(orchestrator
            .Sent<AppendExecutionLogInput>(nameof(IOrchestratorInternalClient.AppendExecutionLog))
            .Select(chunk => chunk.Text));

        Assert.IsNotNull(result);
        Assert.IsFalse(orchestrator.Operations.Contains(nameof(IOrchestratorInternalClient.StartWorkflowStep)));
        Assert.HasCount(1, orchestrator.Sent<CompleteWorkflowStepInput>(nameof(IOrchestratorInternalClient.CompleteWorkflowStep)));
        Assert.IsTrue(printed.StartsWith("Terraform will perform", StringComparison.Ordinal), printed);
        Assert.IsTrue(
            printed.IndexOf("Plan: 1 to add", StringComparison.Ordinal)
            < printed.IndexOf("Apply complete!", StringComparison.Ordinal),
            printed);
        Assert.AreEqual("planned\nApply complete!", result.Transcript);
    }
}
