using Lembos.Core.Execution;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Workflows.InstanceStepGroups;
using Lembos.ServiceDefaults.Temporal;
using Temporalio.Converters;
using static Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups.InstanceStepGroupAnswers;

namespace Lembos.Platform.Worker.Tests.Workflows.InstanceStepGroups;

/// <summary>
/// When an instance step group's plan half goes on and when it stops: what it reads of the group decides whether it
/// works the group at all, whether it goes past the first step, and what the tool is asked to do.
/// </summary>
/// <remarks>
/// Every decision here is read before a move (ADR007), so a wrong one passes silently: a half that went on past an
/// ended attempt would be refused at every step, and one that planned past a failed resolution would plan against
/// nothing it was allowed to reach.
/// </remarks>
[TestClass]
public sealed class InstanceStepGroupRoutingTests
{
    private static readonly InstanceStepGroupRequest Request = new(Guid.CreateVersion7(), 2, Guid.CreateVersion7());

    private static readonly (string, StepStatus) Resolved = (StepKeys.Resolve, StepStatus.Succeeded);

    // ── Routing ──

    // Why: a trigger is redelivered, and a retried attempt opens a new one. A half started for an attempt that has
    // ended would be refused at every step it tried to move.
    [TestMethod]
    public void AnAttemptThatEnded_IsNotWorked()
    {
        var steps = Steps(BlueprintToolType.Terraform);

        Assert.IsNull(InstanceStepGroupRouting.Route(Request, Read(Request, steps, attempt: AttemptStatus.Succeeded)));
        Assert.IsNull(InstanceStepGroupRouting.Route(Request, Read(Request, steps, attempt: AttemptStatus.Failed)));
    }

    // Why: a group whose every step ended has been worked already — a redelivered start of a half that finished.
    [TestMethod]
    public void AGroupThatEnded_IsNotWorked()
    {
        var ended = Read(Request,
        [
            Step(StepKeys.Resolve, StepStatus.Succeeded, resolved: true),
            Step(StepKeys.Init, StepStatus.Succeeded),
            Step(StepKeys.Plan, StepStatus.Failed, "terraform plan failed."),
            Step(StepKeys.Policy, StepStatus.Inactive)
        ]);

        Assert.IsNotNull(ended);
        Assert.IsFalse(ended.Running);
        Assert.IsNull(InstanceStepGroupRouting.Route(Request, ended));
    }

    // Why: a half is started for one group's execution; one that went on against another group's steps would end
    // them in its name.
    [TestMethod]
    public void AGroupNoLongerThere_IsNotWorked()
    {
        Assert.IsNull(Read(Request, Steps(BlueprintToolType.Terraform), groupExecutionId: Guid.CreateVersion7()));
        Assert.IsNull(InstanceStepGroupRouting.Route(Request, null));
    }

    // Why: a person who cancels while a step runs has the group's cancel workflow stop it. A half that started then
    // would start steps the cancel is about to end, and change an instance nobody wants changed any more.
    [TestMethod]
    public void AGroupAPersonAskedToStop_IsNotWorked()
    {
        var stopping = Read(Request, Steps(BlueprintToolType.Terraform, Resolved), isStopping: true);

        Assert.IsNull(InstanceStepGroupRouting.Route(Request, stopping));
        Assert.AreEqual(StepReasons.Stopping, StepReasons.Unresolved(stopping));
        Assert.IsFalse(stopping!.IsLeftToPlan);
    }

    // Why: the last sweep ends exactly the steps routing names, each under the group's own key; a step it left out
    // would hold the attempt open, and one named under another key would be refused.
    [TestMethod]
    [DataRow(nameof(BlueprintToolType.Terraform), PlatformWorkflows.ModuleExecutionQueue)]
    [DataRow(nameof(BlueprintToolType.Helm), PlatformWorkflows.HelmExecutionQueue)]
    public void AGroupStillRunning_IsWorked_EveryStepNamedInItsOrder_OnItsToolsFleet(string toolName, string queue)
    {
        var tool = Enum.Parse<BlueprintToolType>(toolName);
        var steps = Steps(tool);
        var route = InstanceStepGroupRouting.Route(Request, Read(Request, steps, tool));

        Assert.IsNotNull(route);
        Assert.AreEqual(queue, route.TaskQueue);
        Assert.IsNull(route.Unrouted);
        Assert.AreSequenceEqual([.. steps.Select(step => step.StepKey)], [.. route.Steps.Select(step => step.StepKey)]);
        Assert.IsTrue(route.Steps.All(step =>
            step.WorkflowId == Request.WorkflowId && step.Attempt == Request.Attempt
            && step.GroupExecutionId == Request.GroupExecutionId && step.GroupKey == GroupKey));
    }

    // Why: the plan half plans a group that applies as it plans one that only asks. Refused, an apply could never get
    // past its plan.
    [TestMethod]
    public void AGroupThatApplies_IsPlannedLikeOneThatOnlyAsks()
    {
        var applies = InstanceStepGroupRouting.Route(Request, Read(Request, Steps(BlueprintToolType.Terraform)));
        var asks = InstanceStepGroupRouting.Route(
            Request, Read(Request, Steps(BlueprintToolType.Terraform), preview: true));

        Assert.AreEqual(PlatformWorkflows.ModuleExecutionQueue, applies?.TaskQueue);
        Assert.AreEqual(PlatformWorkflows.ModuleExecutionQueue, asks?.TaskQueue);
    }

    // Why: a drift check asks its tool one question in place of a plan and has nothing after it. Routed as a plan, its
    // half would wait for a plan step it does not have and leave the question unasked.
    [TestMethod]
    public void ADriftCheck_IsAskedOnItsToolsFleet_WithItsQuestionInPlaceOfAPlan_AndNoApplyHalf()
    {
        // Given
        var group = InstanceStepGroupSnapshot.Of(Request, DriftCheckAttempt(Request, Resolved))!;

        // When
        var route = InstanceStepGroupRouting.Route(Request, group)!;

        // Then
        Assert.IsTrue(group.IsDriftCheck);
        Assert.IsTrue(group.IsLeftToPlan);
        Assert.AreEqual(StepKeys.Drift, group.PlanningStep);
        Assert.AreEqual(PlatformWorkflows.ModuleExecutionQueue, route.TaskQueue);
        Assert.IsTrue(route.IsDriftCheck);
        Assert.AreSequenceEqual([StepKeys.Init, StepKeys.Drift], [.. route.PlanningSteps.Select(step => step.StepKey)]);
        Assert.IsEmpty(route.ApplyHalf);
    }

    // Why: the plan half ends its own steps, up to the policy step, and leaves the rest to the apply half. A plan half
    // that swept the apply's steps would end them as not reached while the apply half was about to work them.
    [TestMethod]
    [DataRow(nameof(BlueprintToolType.Terraform))]
    [DataRow(nameof(BlueprintToolType.Helm))]
    public void TheHalves_SplitTheStepsAtThePolicyStep(string toolName)
    {
        var tool = Enum.Parse<BlueprintToolType>(toolName);
        var route = InstanceStepGroupRouting.Route(Request, Read(Request, Steps(tool), tool))!;

        Assert.AreSequenceEqual(
            [StepKeys.Resolve, .. StepKeys.PlanningOf(tool), StepKeys.Policy],
            [.. route.PlanHalf.Select(step => step.StepKey)]);
        Assert.AreSequenceEqual([.. StepKeys.PlanningOf(tool)], [.. route.PlanningSteps.Select(step => step.StepKey)]);
        Assert.AreSequenceEqual(
            [StepKeys.ChangingStepOf(tool), StepKeys.ReadingStepOf(tool)],
            [.. route.ApplyHalf.Select(step => step.StepKey)]);
    }

    // Why: a policy step that waits for people to agree is the gap between the halves. Settled as the plan half ends,
    // it would fail as left running, and nobody could approve the plan.
    [TestMethod]
    public void APolicyStepWaitingForApprovals_IsLeftWaiting_AndTheApplysStepsUntouched()
    {
        var route = InstanceStepGroupRouting.Route(Request, Read(Request, Steps(BlueprintToolType.Terraform)))!;

        Assert.AreSequenceEqual(
            [StepKeys.Resolve, StepKeys.Init, StepKeys.Plan],
            [.. route.SettledAfterPlanning(StepStatus.Waiting).Select(step => step.StepKey)]);
    }

    // Why: once policy passed, the apply half takes the steps after it; settled here, they would end as not reached.
    [TestMethod]
    [DataRow(nameof(StepStatus.Succeeded))]
    [DataRow(nameof(StepStatus.Inactive))]
    public void APolicyStepThatPassed_LeavesTheApplysSteps(string policy)
    {
        var route = InstanceStepGroupRouting.Route(Request, Read(Request, Steps(BlueprintToolType.Terraform)))!;

        Assert.AreSequenceEqual(
            [StepKeys.Resolve, StepKeys.Init, StepKeys.Plan, StepKeys.Policy],
            [.. route.SettledAfterPlanning(Enum.Parse<StepStatus>(policy)).Select(step => step.StepKey)]);
    }

    // Why: a plan policy blocked, or one stopped before policy was asked, is never applied. Its apply steps left
    // pending would read as work still to come.
    [TestMethod]
    [DataRow(nameof(StepStatus.Failed))]
    [DataRow(null)]
    public void APolicyStepThatDidNotPass_SettlesEveryStep(string? policy)
    {
        var route = InstanceStepGroupRouting.Route(Request, Read(Request, Steps(BlueprintToolType.Terraform)))!;

        Assert.AreSequenceEqual(
            [.. route.Steps.Select(step => step.StepKey)],
            [.. route.SettledAfterPlanning(policy is null ? null : Enum.Parse<StepStatus>(policy)).Select(step => step.StepKey)]);
    }

    // ── Resolving ──

    // Why: a refusal at resolution — a target gone, state that would move — is the first step's failure, with why.
    // Planning past it would plan against nothing the group was allowed to reach.
    [TestMethod]
    public void AFailedResolution_StopsTheHalf_WithWhyItFailed()
    {
        var group = Read(Request,
        [
            Step(StepKeys.Resolve, StepStatus.Failed, "Execution target 'aws/prod' is draining and is not accepting work."),
            Step(StepKeys.Init, StepStatus.Pending),
            Step(StepKeys.Plan, StepStatus.Pending),
            Step(StepKeys.Policy, StepStatus.Pending)
        ]);

        Assert.AreEqual(
            "Execution target 'aws/prod' is draining and is not accepting work.", StepReasons.Unresolved(group));
    }

    [TestMethod]
    [DataRow(nameof(BlueprintToolType.Terraform))]
    [DataRow(nameof(BlueprintToolType.Helm))]
    public void AResolvedGroup_GoesOn(string toolName)
    {
        var tool = Enum.Parse<BlueprintToolType>(toolName);
        var group = Read(Request, Steps(tool, Resolved), tool);

        Assert.IsNull(StepReasons.Unresolved(group));
        Assert.IsTrue(group!.IsLeftToPlan);
    }

    // Why: the attempt can end while the half waits on its first step — a retry, a cancel. What it tells its history
    // then is that it stopped, not a resolution that never came.
    [TestMethod]
    public void AGroupThatStoppedRunning_StopsTheHalf()
    {
        Assert.AreEqual(
            StepReasons.Ended,
            StepReasons.Unresolved(Read(Request, Steps(BlueprintToolType.Terraform), attempt: AttemptStatus.Failed)));
        Assert.AreEqual(StepReasons.Ended, StepReasons.Unresolved(null));
    }

    // ── The tool's work and policy ──

    // Why: an activity runs at least once. A try that finds the plan or diff recorded — its activity lost only on the
    // way back — must not plan again, nor plan after a step before it failed.
    [TestMethod]
    public void NothingIsLeftToPlan_OnceThePlanEnded_OrAStepBeforeItFailed()
    {
        var planned = Read(Request, Steps(
            BlueprintToolType.Terraform, Resolved, (StepKeys.Init, StepStatus.Succeeded), (StepKeys.Plan, StepStatus.Succeeded)));

        var unprepared = Read(Request, Steps(BlueprintToolType.Terraform, Resolved, (StepKeys.Init, StepStatus.Failed)));

        var compared = Read(Request, Steps(
            BlueprintToolType.Helm,
            Resolved,
            (StepKeys.Init, StepStatus.Succeeded),
            (StepKeys.Render, StepStatus.Succeeded),
            (StepKeys.Diff, StepStatus.Succeeded)), BlueprintToolType.Helm);

        var unrendered = Read(Request, Steps(
            BlueprintToolType.Helm,
            Resolved,
            (StepKeys.Init, StepStatus.Succeeded),
            (StepKeys.Render, StepStatus.Failed)), BlueprintToolType.Helm);

        Assert.IsFalse(planned!.IsLeftToPlan);
        Assert.IsFalse(unprepared!.IsLeftToPlan);
        Assert.IsFalse(compared!.IsLeftToPlan);
        Assert.IsFalse(unrendered!.IsLeftToPlan);
    }

    // Why: a chart's diff counts what changed in the cluster only for a redeploy. Lost on the way to the tool,
    // the run would find nothing to change, succeed, and leave the drift. Set for any other release, a deploy would undo
    // changes nobody was asked about.
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void OnlyARedeploy_HasItsToolPutBackDrift(bool redeploys)
    {
        var group = InstanceStepGroupSnapshot.Of(Request, ReleaseAttempt(Request, redeploys, Resolved))!;

        Assert.AreEqual(redeploys, InstanceStepGroupExecutor.WorkRequest(group, StepKeys.Init).Redeploys);
        Assert.IsFalse(Read(Request, Steps(BlueprintToolType.Helm, Resolved), BlueprintToolType.Helm)!.Redeploys);
    }

    // Why: a step a killed worker left running numbers its next try's output under the group's interruptions — and only
    // putting it back counts one. Left running, the retry's first chunks would land on the first try's numbers.
    [TestMethod]
    public void AToolStepLeftRunning_IsPutBackBeforeItIsTriedAgain()
    {
        var group = Read(Request, Steps(
            BlueprintToolType.Helm,
            Resolved,
            (StepKeys.Init, StepStatus.Succeeded),
            (StepKeys.Render, StepStatus.Running)), BlueprintToolType.Helm);

        Assert.AreSequenceEqual(
            [StepKeys.Render],
            [.. InstanceStepGroupExecutor.LeftRunning(group!, StepKeys.PlanningOf(BlueprintToolType.Helm))]);
    }

    // Why: policy judges the plan or diff that was recorded; asked of one that failed, the Orchestrator refuses — the
    // policy step follows it — and the refusal would spend the bookkeeping's retries.
    [TestMethod]
    [DataRow(nameof(BlueprintToolType.Terraform))]
    [DataRow(nameof(BlueprintToolType.Helm))]
    public void PolicyIsAsked_OnlyOfAPlanThatPassed(string toolName)
    {
        var tool = Enum.Parse<BlueprintToolType>(toolName);
        InstanceStepGroupSnapshot? Planned(StepStatus status) =>
            Read(Request, Steps(tool, Resolved, (StepKeys.PlanningStepOf(tool), status)), tool);

        Assert.IsTrue(InstanceStepGroupMoveResolver.PolicyIsDue(Planned(StepStatus.Succeeded)));
        Assert.IsFalse(InstanceStepGroupMoveResolver.PolicyIsDue(Planned(StepStatus.Failed)));
        Assert.IsFalse(InstanceStepGroupMoveResolver.PolicyIsDue(Planned(StepStatus.Running)));
    }

    // ── What crosses the workflow ──

    // Why: routing returns this and every activity after it takes it, as a Temporal payload, and the tool's work
    // returns its outcome the same way. A shape the converter could not read back would fail the half at its second
    // activity, with a serializer's exception.
    [TestMethod]
    public void ARouteAndAnOutcome_SurviveThePayloadConverter()
    {
        var route = InstanceStepGroupRouting.Route(
            Request, Read(Request, Steps(BlueprintToolType.Helm), BlueprintToolType.Helm))!;
        var outcome = new InstanceStepToolOutcome(StepReasons.Stopping, Stopped: true);
        var converter = TemporalPayloads.DataConverter.PayloadConverter;

        var returned = converter.ToValue<InstanceStepGroupRoute>(converter.ToPayload(route));

        Assert.AreEqual(route.Request, returned.Request);
        Assert.AreEqual(route.TaskQueue, returned.TaskQueue);
        Assert.AreSequenceEqual([.. route.Steps], [.. returned.Steps]);
        Assert.AreEqual(outcome, converter.ToValue<InstanceStepToolOutcome>(converter.ToPayload(outcome)));
    }
}
