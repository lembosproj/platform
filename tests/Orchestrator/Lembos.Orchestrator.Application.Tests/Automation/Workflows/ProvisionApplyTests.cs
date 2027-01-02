using Lembos.Core.Authorization;
using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Automation.Workflows.Releases;
using Lembos.Orchestrator.Application.Delivery.Instances;
using Lembos.Orchestrator.Application.Governance.Policies;
using Lembos.Orchestrator.Application.Tests.Fixtures;
using Lembos.Orchestrator.Domain.Aggregates.Automation;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Groups;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;
using Lembos.Orchestrator.Infrastructure.Persistence;
using Lembos.Orchestrator.Infrastructure.ReadStores.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Automation;
using Lembos.Orchestrator.Infrastructure.Repositories.Catalog;
using Lembos.Orchestrator.Infrastructure.Repositories.Delivery;
using Lembos.Orchestrator.Infrastructure.Repositories.Governance;
using Lembos.Orchestrator.Infrastructure.Repositories.Infrastructure;
using Lembos.Orchestrator.Infrastructure.Transcripts;
using Microsoft.EntityFrameworkCore;

namespace Lembos.Orchestrator.Application.Tests.Automation.Workflows;

/// <summary>
/// A provision workflow applies (ADR012): a person's apply is refused at once where before-deploy policy blocks it; each
/// group plans, its policy step asks on-plan and before-deploy policy of the plan and waits there for the people policy
/// asks for, the group applies only the plan that was approved, and records what stands on the group's instance. People
/// approve, reject and cancel a group; the group stays held from the plan to the end.
/// </summary>
[TestClass]
public class ProvisionApplyTests
{
    private OrchestratorDatabase _database = null!;

    /// <summary>A second person, who may approve what the scenario's actor asked for.</summary>
    private Guid Reviewer { get; set; }
    private TranscriptFolder _transcripts = null!;
    private TranscriptStore _store = null!;

    [TestInitialize]
    public void Setup()
    {
        _database = new OrchestratorDatabase();
        _transcripts = new TranscriptFolder();
        _store = _transcripts.Store();
    }

    [TestCleanup]
    public void Cleanup()
    {
        _database.Dispose();
        _transcripts.Dispose();
    }

    // ── Policy and approval ──

    // Why: an approval is given on the plan it agrees to. The policy step that judged the plan holds it for the people
    // its verdicts ask for, and keeps them on its report, so a reader sees who it waits for beside the rule that asked.
    [TestMethod]
    public async Task ThePolicyStep_AsksForTheApprovalsPolicyAsksFor_AndWaitsForThem()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);

        // When
        await PlannedAsync(applied, hasChanges: true);

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        Assert.AreEqual($"Waiting for 1 approver for {SecondPairOfEyes}.", policy.Reason);
        var report = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report);
        Assert.AreSequenceEqual([PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy], report.Checkpoints);
        Assert.AreEqual(SecondPairOfEyes, report.Verdicts.Single().PolicyName);
        Assert.AreSequenceEqual(
            [new ApprovalRequirement(applied.Policy, SecondPairOfEyes, 1, ApproverScope.OwningGroupAndAbove)],
            report.Approvals!.Requirements);
        Assert.IsEmpty(report.Approvals.Approvals);
        Assert.AreEqual(StepStatus.Pending, (await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply)).Status);
    }

    // Why: before-deploy policy is asked of each plan at its policy step, beside plan time. A rule asking for people there
    // and asked only when the apply was made would let the plan through with nobody agreeing to it.
    [TestMethod]
    public async Task ABeforeDeployPolicyAskingForApproval_IsAskedAtThePolicyStep_OfThePlan()
    {
        // Given
        var applied = await AppliedAsync(preDeployApprovalPolicy: true);

        // When
        await PlannedAsync(applied, hasChanges: true);

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        var report = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report);
        Assert.AreEqual(PolicyEvaluationPhase.BeforeDeploy, report.Verdicts.Single().EvaluationPhase);
        Assert.AreEqual(1, report.Approvals!.Requirements.Single().Required);
    }

    // Why: a policy published after the apply was asked for is still asked of its plan. Judged only when the request
    // was made, a block published since would never stop the change.
    [TestMethod]
    public async Task ABeforeDeployPolicyThatBlocks_PublishedAfterTheApplyWasMade_FailsThePolicyStep()
    {
        // Given
        var applied = await AppliedAsync();
        await SeedPolicyAsync(applied.Scenario, PolicyEvaluationPhase.BeforeDeploy, blocks: true);

        // When
        await PlannedAsync(applied, hasChanges: true);

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Failed, policy.Status);
        Assert.Contains("charts-only", policy.Error!);
        Assert.IsNull(Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report).Approvals);
    }

    // Why: nothing to change is nothing to agree to. Holding it for a person would ask them to approve a plan that does
    // nothing, and the instance would never record the spec version it now stands at.
    [TestMethod]
    public async Task APlanWithNoChanges_PassesThePolicyStep_SkipsTheApply_AndStillReadsTheOutputs()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);

        // When
        await PlannedAsync(applied, hasChanges: false);

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Succeeded, policy.Status);
        Assert.IsNull(Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report).Approvals);
        Assert.AreEqual(StepStatus.Skipped, (await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply)).Status);
        Assert.AreEqual("No changes.", (await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply)).Reason);
        Assert.AreEqual(StepStatus.Pending, (await StepAsync(applied.Group, InstanceWorkflow.Keys.Outputs)).Status);
    }

    [TestMethod]
    public async Task APlanNoPolicyAppliesTo_GoesStraightOn()
    {
        // Given
        var applied = await AppliedAsync();

        // When
        await PlannedAsync(applied, hasChanges: true);

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Inactive, policy.Status);
        Assert.AreEqual(GroupExecution.NoPolicyApplies, policy.Reason);
        Assert.AreEqual(StepStatus.Pending, (await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply)).Status);
    }

    // Why: a on-plan policy that blocks must stop an apply. Recorded and passed, as a speculative plan's verdict is, it
    // would let the change through.
    [TestMethod]
    public async Task AnOnPlanPolicyThatBlocks_FailsThePolicyStep_WithItsVerdicts()
    {
        // Given
        var applied = await AppliedAsync(blockingPolicy: true);

        // When
        await PlannedAsync(applied, hasChanges: true);

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Failed, policy.Status);
        Assert.Contains("charts-only", policy.Error!);
        Assert.IsTrue(Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report).Blocks);
    }

    // Why: a page draws what the server says and decides nothing. If the read left the title, the plan's changes or who
    // may agree to the page, each page would work them out its own way, and two would disagree.
    [TestMethod]
    public async Task AnApplyWaitingForApproval_IsReadWithItsTitle_ItsChanges_WhatItWaitsOn_AndItsGraph()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        await PlannedAsync(applied, hasChanges: true);

        // When
        var read = await ReadAsync(applied, Reviewer, Permission.AutomationWorkflowsApprove);

        // Then
        Assert.StartsWith("Apply ", read.Title);
        Assert.AreEqual(new ChangeCountsDto(1, 0, 0, true), read.Changes);
        Assert.AreEqual(InstanceWorkflow.Keys.Policy, read.WaitingOn?.StepKey);
        Assert.AreEqual(WorkflowStepType.EvaluatePolicy, read.WaitingOn?.Type);
        Assert.IsFalse(read.CanRetry);
        var group = read.Executions.Single(execution => execution.Id == applied.Group);
        Assert.Contains("Waiting for 1 approver", group.WaitingOn!);
        Assert.AreEqual(read.Changes, group.Changes);
        Assert.IsNotNull(group.StartedAt);
        Assert.AreEqual(WorkflowDetailReader.StartNode, read.Graph.Nodes[0].Key);
        Assert.IsTrue(read.Graph.Edges.Any(edge => edge.To == group.GroupKey));
        Assert.IsTrue(read.Graph.Nodes.Any(node => node.GroupKey == group.GroupKey));
        Assert.IsTrue(
            read.Graph.Nodes.Where(node => node.GroupKey is not null).All(node => node.BoxKey is not null),
            "Work in one environment is drawn in that environment's box.");
    }

    // Why: the Worker names each resource a plan would act on, and a reader compares plans by them. Lost on the way to the
    // step, a preview and its update could only be compared by their counts.
    [TestMethod]
    public async Task APlansChanges_AreKeptOnItsStep_AndRead()
    {
        // Given
        var applied = await AppliedAsync();

        // When
        await PlannedAsync(applied, hasChanges: true, changes: [new PlannedChangeInput("aws_db_instance.this", "Update")], omitted: 2);

        // Then
        var plan = (await ReadAsync(applied, Reviewer)).Executions
            .SelectMany(execution => execution.Steps)
            .Single(step => step.StepKey == InstanceWorkflow.Keys.Plan);
        var report = Assert.IsInstanceOfType<PlanReportDto>(plan.Report);
        Assert.AreEqual(new PlannedChangeDto("aws_db_instance.this", ChangeAction.Update), report.Changes!.Single());
        Assert.AreEqual(2, report.Omitted);
    }

    // Why: the person who asked for the work never approves or rejects it. Offered the button, they would press it and be
    // refused.
    [TestMethod]
    public async Task TheApproval_IsOfferedToAnotherPersonWhoMayGiveIt_NeverToWhoAskedOrToWhoMayNot()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        await PlannedAsync(applied, hasChanges: true);

        // When
        var reviewer = ApprovalOf(await ReadAsync(applied, Reviewer, Permission.AutomationWorkflowsApprove));
        var requester = ApprovalOf(await ReadAsync(applied, applied.Scenario.ActorId, Permission.AutomationWorkflowsApprove));
        var unpermitted = ApprovalOf(await ReadAsync(applied, Reviewer));

        // Then
        Assert.IsTrue(reviewer.CanApprove);
        Assert.IsTrue(reviewer.CanReject);
        Assert.IsFalse(requester.CanApprove);
        Assert.IsFalse(requester.CanReject, "Whoever asked for the work cancels it rather than rejecting it.");
        Assert.IsFalse(unpermitted.CanApprove);
        Assert.IsFalse(unpermitted.CanReject);
    }

    [TestMethod]
    public async Task ARejectedApply_CanBeRetried()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        await PlannedAsync(applied, hasChanges: true);

        // When
        await SendAsync(context => Acts(context, Reviewer).RejectAsync(applied.Group, applied.Policy, "Not now."));
        await AdvanceAsync(applied.WorkflowId);

        // Then
        var read = await ReadAsync(applied, Reviewer, Permission.AutomationWorkflowsApprove);
        Assert.AreEqual(AttemptStatus.Rejected, read.Status);
        Assert.IsTrue(read.CanRetry);
        Assert.IsNull(read.WaitingOn);
    }

    // Why: the approval asks for a second person. The command takes the approver from the caller, never from the input,
    // so the person who asked for the work cannot approve it by naming somebody else.
    [TestMethod]
    public async Task ThePersonWhoAskedForTheApply_CannotApproveIt()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        await PlannedAsync(applied, hasChanges: true);

        // When / Then
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => SendAsync(context => Acts(context, applied.Scenario.ActorId).ApproveAsync(applied.Group, applied.Policy)));
        Assert.Contains("asked for this work", refused.Message);
    }

    [TestMethod]
    public async Task ASecondPersonsApproval_PassesTheApproval_AndAsksReachOverTheResource()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        await PlannedAsync(applied, hasChanges: true);
        var guard = new TestOwnershipGuard();

        // When
        await SendAsync(context => Acts(context, Reviewer, guard).ApproveAsync(applied.Group, applied.Policy));

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Succeeded, policy.Status);
        var report = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report);
        var given = report.Approvals!.Approvals.Single();
        Assert.AreEqual((applied.Policy, Reviewer), (given.PolicyId, given.ApprovedById));
        Assert.AreEqual(SecondPairOfEyes, report.Verdicts.Single().PolicyName);
        Assert.AreEqual(applied.Scenario.Resource.OwnerId, guard.Consulted.Single());
    }

    // Why: a suspended policy is not evaluated for new work, and the plan already waiting for its approval waited for
    // ever, though nothing asked anybody to agree any more.
    [TestMethod]
    public async Task SuspendingThePolicyAPlanWaitsFor_PassesThePlansPolicyStep()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        await PlannedAsync(applied, hasChanges: true);

        // When
        await SendAsync(context => new SuspendPolicyCommandHandler(
                new PolicyRepository(context), new GroupExecutionRepository(context),
                new TestPrincipal(applied.Scenario.ActorId), new TestOwnershipGuard())
            .Handle(new SuspendPolicyCommand(applied.Policy, " Under review. "), CancellationToken.None).AsTask());

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Succeeded, policy.Status);
        var approvals = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report).Approvals!;
        Assert.AreEqual("was suspended: Under review.", approvals.Released!.Single().Because);
        Assert.IsEmpty(approvals.Approvals);
    }

    // Why: suspending a policy lets the work waiting for it go on, so the person about to do it is shown that work first.
    [TestMethod]
    public async Task APolicysWaitingWork_IsThePlanWaitingForIt_WhichWouldGoOn()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        await PlannedAsync(applied, hasChanges: true);

        // When
        await using var reading = _database.NewContext();
        var waiting = await new GetPolicyWaitingWorkQueryHandler(
                new GroupExecutionRepository(reading), new GroupExecutionReadStore(reading))
            .Handle(new GetPolicyWaitingWorkQuery(applied.Policy), CancellationToken.None);
        var unrelated = await new GetPolicyWaitingWorkQueryHandler(
                new GroupExecutionRepository(reading), new GroupExecutionReadStore(reading))
            .Handle(new GetPolicyWaitingWorkQuery(Guid.CreateVersion7()), CancellationToken.None);

        // Then
        var row = waiting.Single();
        Assert.AreEqual(applied.Group, row.Work.Id);
        Assert.IsTrue(row.GoesOn);
        Assert.IsEmpty(row.StillWaitsFor);
        Assert.IsEmpty(unrelated);
    }

    // Why: the worker's activity that asks the policy step may be delivered again while the step waits. Asked afresh, the
    // step would start its count over, and an approval already given would be lost without anybody taking it back.
    [TestMethod]
    public async Task ThePolicyStepAskedAgain_WhileItWaits_KeepsTheApprovalsAlreadyGiven()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true, approvers: 2);
        await PlannedAsync(applied, hasChanges: true);
        await SendAsync(context => Acts(context, Reviewer).ApproveAsync(applied.Group, applied.Policy));

        // When
        await AskPolicyAsync(applied);

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        var approvals = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report).Approvals!;
        Assert.AreEqual(Reviewer, approvals.Approvals.Single().ApprovedById);
        Assert.AreEqual(new ApprovalOwed(applied.Policy, SecondPairOfEyes, ApproverScope.OwningGroupAndAbove, 2, 1), approvals.Owed.Single());
        Assert.AreEqual($"Waiting for 1 approver for {SecondPairOfEyes}.", policy.Reason);
    }

    [TestMethod]
    public async Task ARejection_EndsTheGroupRejected_GivesTheInstanceBack_AndEndsTheAttemptRejected()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        await PlannedAsync(applied, hasChanges: true);

        // When
        await SendAsync(context => Acts(context, Reviewer).RejectAsync(applied.Group, applied.Policy, "It destroys the database."));
        await AdvanceAsync(applied.WorkflowId);

        // Then
        await using var reading = _database.NewContext();
        var group = (await new GroupExecutionRepository(reading).GetAsync(applied.Group))!;
        Assert.AreEqual(StepStatus.Rejected, group.Status);
        Assert.IsFalse(group.HoldsInstance);
        var workflow = (await new WorkflowRepository(reading).GetAsync(applied.WorkflowId))!;
        Assert.AreEqual(AttemptStatus.Rejected, workflow.LatestAttempt!.Status);
    }

    // ── Who may agree ──

    // Why: by default a policy asks the group that owns the work or a group above it, so a lead above the team may agree.
    // Refused, a team where nobody but the requester holds the approve permission could never go on.
    [TestMethod]
    public async Task AMemberOfAGroupAbove_MayApprove_ForAPolicyThatAsksTheGroupsAbove()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        var lead = await LeadAboveAsync(applied.Scenario);
        await PlannedAsync(applied, hasChanges: true);

        // When
        await SendAsync(context => Acts(context, lead).ApproveAsync(applied.Group, applied.Policy));

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Succeeded, policy.Status);
        Assert.AreEqual(lead, Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report).Approvals!.Approvals.Single().ApprovedById);
    }

    // Why: a policy that asks only the owning group is for the people who know the work. A lead above the team, holding
    // the approve permission and reaching the work, is still not one of them, and is told whom the policy asks.
    [TestMethod]
    public async Task AMemberOfAGroupAbove_IsRefused_ForAPolicyThatAsksOnlyTheOwningGroup_AndToldWhichGroupItAsks()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true, scope: ApproverScope.OwningGroup);
        var lead = await LeadAboveAsync(applied.Scenario);
        await PlannedAsync(applied, hasChanges: true);

        // When
        var approving = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => SendAsync(context => Acts(context, lead).ApproveAsync(applied.Group, applied.Policy)));
        var rejecting = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => SendAsync(context => Acts(context, lead).RejectAsync(applied.Group, applied.Policy, "Not now.")));

        // Then
        Assert.AreEqual($"Only members of the group that owns this work may approve this for {SecondPairOfEyes}.", approving.Message);
        Assert.AreEqual($"Only members of the group that owns this work may reject this for {SecondPairOfEyes}.", rejecting.Message);
        Assert.AreEqual(StepStatus.Waiting, (await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy)).Status);
    }

    // Why: the approve permission and reach over the work are not enough. Somebody in no group near the work would agree
    // to a change nobody who answers for it has seen.
    [TestMethod]
    public async Task SomebodyOutsideTheOwningGroupAndTheGroupsAboveIt_IsRefused()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        var elsewhere = new Group("elsewhere");
        _database.Context.Groups.Add(elsewhere);
        await _database.Context.SaveChangesAsync();
        var outsider = await DeliveryScenario.SeedApproverAsync(_database.Context, elsewhere.Id, "Linus");
        await PlannedAsync(applied, hasChanges: true);

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => SendAsync(context => Acts(context, outsider).ApproveAsync(applied.Group, applied.Policy)));

        // Then
        Assert.AreEqual(
            $"Only members of the group that owns this work or a group above it may approve this for {SecondPairOfEyes}.",
            refused.Message);
    }

    // Why: each policy is agreed to on its own. Pooled, one approval would meet two policies that each ask for somebody,
    // and the second would pass without anybody agreeing to it.
    [TestMethod]
    public async Task AStepTwoPoliciesAskPeopleFor_IsApprovedForEachOnItsOwn_AndPassesOnlyOnceBothAre()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        var board = await SeedPolicyAsync(applied.Scenario, PolicyEvaluationPhase.OnPlan, blocks: false, name: "change-board");
        await PlannedAsync(applied, hasChanges: true);

        // When
        await SendAsync(context => Acts(context, Reviewer).ApproveAsync(applied.Group, applied.Policy));
        var halfway = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        var again = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => SendAsync(context => Acts(context, Reviewer).ApproveAsync(applied.Group, applied.Policy)));
        await SendAsync(context => Acts(context, Reviewer).ApproveAsync(applied.Group, board));

        // Then
        Assert.AreEqual(StepStatus.Waiting, halfway.Status);
        Assert.AreEqual("Waiting for 1 approver for default/change-board.", halfway.Reason);
        Assert.AreEqual($"You have already approved this for {SecondPairOfEyes}.", again.Message);

        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Succeeded, policy.Status);
        var approvals = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report).Approvals!;
        Assert.AreSequenceEqual([applied.Policy, board], [.. approvals.Approvals.Select(given => given.PolicyId)]);
        Assert.IsTrue(approvals.Approvals.All(given => given.ApprovedById == Reviewer));
        Assert.IsTrue(approvals.Owed.All(owed => owed is { Required: 1, Collected: 1 }));
    }

    // Why: a no for one policy is a no for the work, whatever the other policies have. Kept without the policy, a reader
    // could not tell which rule's people said no.
    [TestMethod]
    public async Task ARejectionForOnePolicy_RejectsTheStep_AndRecordsWhichPolicyItWasFor()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        var board = await SeedPolicyAsync(applied.Scenario, PolicyEvaluationPhase.OnPlan, blocks: false, name: "change-board");
        await PlannedAsync(applied, hasChanges: true);
        await SendAsync(context => Acts(context, Reviewer).ApproveAsync(applied.Group, applied.Policy));

        // When
        await SendAsync(context => Acts(context, Reviewer).RejectAsync(applied.Group, board, "The board has not met."));

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Rejected, policy.Status);
        var approvals = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report).Approvals!;
        Assert.AreEqual((board, Reviewer, "The board has not met."), (approvals.RejectedFor, approvals.RejectedById, approvals.RejectedBecause));
        Assert.AreEqual(applied.Policy, approvals.Approvals.Single().PolicyId, "The approval given for the other policy is kept.");
        Assert.AreEqual(StepStatus.Cancelled, (await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply)).Status);
    }

    // Why: a page draws a row per policy and decides nothing. If the row did not say what the reader may do for it, a lead
    // above the team would be offered Approve on a row only the team may give, and be refused when they press it.
    [TestMethod]
    public async Task EachApprovalRow_SaysWhatTheReaderMayDoForItsPolicy_AndTheStepSaysWhetherTheyMayForAny()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        var board = await SeedPolicyAsync(
            applied.Scenario, PolicyEvaluationPhase.OnPlan, blocks: false, scope: ApproverScope.OwningGroup, name: "change-board");
        var lead = await LeadAboveAsync(applied.Scenario);
        await PlannedAsync(applied, hasChanges: true);

        // When
        var leadBefore = ApprovalOf(await ReadAsync(applied, lead, Permission.AutomationWorkflowsApprove));
        await SendAsync(context => Acts(context, lead).ApproveAsync(applied.Group, applied.Policy));
        var leadAfter = ApprovalOf(await ReadAsync(applied, lead, Permission.AutomationWorkflowsApprove));
        var member = ApprovalOf(await ReadAsync(applied, Reviewer, Permission.AutomationWorkflowsApprove));
        var unpermitted = ApprovalOf(await ReadAsync(applied, Reviewer));

        // Then
        Assert.AreEqual((true, true), RowActs(leadBefore, applied.Policy));
        Assert.AreEqual((false, false), RowActs(leadBefore, board), "Only the owning group may give it.");
        Assert.AreEqual((true, true), (leadBefore.CanApprove, leadBefore.CanReject));

        Assert.AreEqual((false, true), RowActs(leadAfter, applied.Policy), "Agreed already, they may still say no.");
        Assert.AreEqual((false, false), RowActs(leadAfter, board));
        Assert.AreEqual((false, true), (leadAfter.CanApprove, leadAfter.CanReject));
        Assert.AreEqual(lead, Row(leadAfter, applied.Policy).Approvals.Single().ApprovedById);

        Assert.AreEqual((false, true), RowActs(member, applied.Policy), "It has every approval it asks for.");
        Assert.AreEqual((true, true), RowActs(member, board));
        Assert.AreEqual((true, true), (member.CanApprove, member.CanReject));

        Assert.AreEqual((false, false), RowActs(unpermitted, board));
        Assert.AreEqual((false, false), (unpermitted.CanApprove, unpermitted.CanReject));
    }

    // Why: a policy whose rule held and that only asks people to agree is read on its approval row. Listed again among the
    // checks, it would read as a rule that passed beside a row that says the work still waits for it. A warning that
    // asks for a person stays among the checks: what it found is why it asks.
    [TestMethod]
    public async Task ThePolicyStepsChecks_LeaveOutAPolicyWhoseRuleHeldAndThatOnlyAsksPeople_AndItsAsksSayWhatEachPolicyAsks()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        var board = await SeedPolicyAsync(
            applied.Scenario, PolicyEvaluationPhase.OnPlan, blocks: false, scope: ApproverScope.OwningGroup, name: "change-board");
        var preferred = TestData.Policy(applied.Scenario.OwnerId, applied.Scenario.ActorId, "charts-preferred", PolicyCategory.ReleaseGuard);
        preferred.PublishNewVersion(
            "1", PolicyEnforcement.Warn, PolicyEvaluationPhase.OnPlan,
            [PolicyRule.Equals(PolicyFact.InstanceTool, "helm", "Charts are preferred here.")], null, null, applied.Scenario.ActorId);
        _database.Context.Policies.Add(preferred);
        await _database.Context.SaveChangesAsync();

        // When
        await PlannedAsync(applied, hasChanges: true);

        // Then
        var report = Assert.IsInstanceOfType<EvaluatePolicyReportDto>(ApprovalOf(await ReadAsync(applied, Reviewer)).Report);
        Assert.HasCount(3, report.Verdicts);
        var warning = report.Checks.Single();
        Assert.AreEqual(("default/charts-preferred", PolicyOutcome.Warn), (warning.PolicyName, warning.Outcome));
        Assert.AreSequenceEqual(
            [
                new ApprovalRequirementDto(board, "default/change-board", 1, ApproverScope.OwningGroup),
                new ApprovalRequirementDto(preferred.Id, "default/charts-preferred", 1, ApproverScope.OwningGroupAndAbove),
                new ApprovalRequirementDto(applied.Policy, SecondPairOfEyes, 1, ApproverScope.OwningGroupAndAbove)
            ],
            report.Asks);
        Assert.AreSequenceEqual(
            [board, preferred.Id, applied.Policy], [.. report.Approvals!.Owed.Select(row => row.PolicyId)]);
    }

    // Why: nobody in the owning group but whoever asked holds the approve permission, and the policy asks nobody above it.
    // Said only as waiting, the work would wait for people who do not exist. A policy that asks the groups above is met by
    // the lead there, so it says nothing more.
    [TestMethod]
    [DataRow(ApproverScope.OwningGroup, true)]
    [DataRow(ApproverScope.OwningGroupAndAbove, false)]
    public async Task WhereNobodyInTheScopeMayApprove_TheStepSaysSo_AsItStartsToWait(ApproverScope scope, bool shortOf)
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true, scope: scope, reviewerApproves: false);
        await LeadAboveAsync(applied.Scenario);

        // When
        await PlannedAsync(applied, hasChanges: true);

        // Then
        var policy = await StepAsync(applied.Group, InstanceWorkflow.Keys.Policy);
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        Assert.AreEqual(
            shortOf
                ? $"Waiting for 1 approver for {SecondPairOfEyes}. Nobody is left who can approve this for {SecondPairOfEyes}: "
                  + $"it needs people in the group that owns this work holding {PermissionNames.AutomationWorkflowsApprove}, other than "
                  + "the person who asked. It waits until somebody there is given that permission."
                : $"Waiting for 1 approver for {SecondPairOfEyes}.",
            policy.Reason);
    }

    // ── The apply ──

    // Why: the group was held from the plan to here, so a different plan means something changed outside Lembos.
    // Applied anyway, it would change what nobody approved.
    [TestMethod]
    public async Task TheApply_StartsOnlyWhenThePlanMadeAgainIsTheApprovedOne()
    {
        // Given
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true);

        // When
        var changed = await StartApplyAsync(applied, "sha256:different");

        // Then
        Assert.IsFalse(changed);
        var apply = await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply);
        Assert.AreEqual(StepStatus.Failed, apply.Status);
        Assert.Contains("changed since it was approved", apply.Error!);
        Assert.Contains("outside Lembos", apply.Error!);
    }

    // Why: the try before was this step's own, interrupted after part of the approved changes. Blaming something
    // outside Lembos sent a person to look for a change nobody made.
    [TestMethod]
    public async Task AnApplyInterruptedPartway_SaysSo_WhenItsPlanNoLongerMatches()
    {
        // Given
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint));
        await SendAsync(context => Steps(context).InterruptAsync(applied.Group, InstanceWorkflow.Keys.Apply));

        // When
        var changed = await StartApplyAsync(applied, "sha256:smaller");

        // Then
        Assert.IsFalse(changed);
        var apply = await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply);
        Assert.AreEqual(StepStatus.Failed, apply.Status);
        Assert.Contains("interrupted when its worker went away", apply.Error!);
        Assert.DoesNotContain("outside Lembos", apply.Error!);
    }

    // Why: a retry refused after an interruption said only that the plan "holds a change the approved one did not", and
    // ended with no log, though the interrupted try had printed how far it got. The person asked to plan again could
    // not see why, nor what had been made.
    [TestMethod]
    public async Task AnInterruptedApplyRefused_NamesTheChange_AndKeepsWhatItsTryPrinted()
    {
        // Given
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true, Approved);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint, Approved));
        var applyId = (await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply)).Id;
        await _store.AppendAsync(new TranscriptChunk(applied.Group, applyId, 1, 1, "Interrupt received.\n"));
        await SendAsync(context => Steps(context).InterruptAsync(applied.Group, InstanceWorkflow.Keys.Apply));

        // When
        var changed = await StartApplyAsync(applied, "sha256:other",
            [new("module.this.azurerm_subnet.a", "Replace")]);

        // Then
        Assert.IsFalse(changed);
        var apply = await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply);
        Assert.Contains("replace module.this.azurerm_subnet.a, where the approved plan had delete", apply.Error!);
        Assert.IsNotNull(apply.Transcript, "What the interrupted try printed is kept with the failure.");
    }

    // Why: the worker that waits out an interruption knows when it tries again, and nothing else does. Kept only in the
    // worker, the run read "retrying" for six minutes with nothing moving (finding 66 of the AKS install test of 1.0.0).
    [TestMethod]
    public async Task AnInterruptedApply_ReadsWhenItIsTriedAgain()
    {
        // Given
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint));
        var due = new DateTimeOffset(2026, 12, 4, 21, 49, 9, TimeSpan.Zero);

        // When
        await SendAsync(context => Steps(context).InterruptAsync(applied.Group, InstanceWorkflow.Keys.Apply, due));

        // Then
        var read = await ReadAsync(applied, Guid.CreateVersion7(), Permission.AutomationWorkflowsRead);
        var apply = read.Executions.SelectMany(execution => execution.Steps).Single(step => step.StepKey == InstanceWorkflow.Keys.Apply);
        Assert.AreEqual(StepStatus.Pending, apply.Status);
        Assert.AreEqual(due, apply.RetryAt);
    }

    private static readonly PlannedChangeInput[] Approved =
    [
        new("module.this.azurerm_subnet.a", "Delete"),
        new("module.this.azurerm_subnet.b", "Delete"),
        new("module.this.azurerm_subnet.c", "Replace")
    ];

    // Why: a destroy interrupted partway planned the rest of its own approved deletions on the next try, and was refused
    // for a changed plan. Finishing it then took a Keep and a new teardown with a new approval (finding 35 of the AKS
    // install test of 1.0.0).
    [TestMethod]
    public async Task AnApplyInterruptedPartway_GoesOn_WhenItsPlanIsOnlyWhatIsLeftOfTheApprovedOne()
    {
        // Given
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true, Approved);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint, Approved));
        await SendAsync(context => Steps(context).InterruptAsync(applied.Group, InstanceWorkflow.Keys.Apply));

        // When
        var resumed = await StartApplyAsync(applied, "sha256:smaller",
            [new("module.this.azurerm_subnet.b", "Delete"), new("module.this.azurerm_subnet.c", "Create")]);

        // Then
        Assert.IsTrue(resumed);
        Assert.AreEqual(StepStatus.Running, (await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply)).Status);
    }

    // Why: "less" is only ever less of what a person agreed to. A change the approved plan never named is refused,
    // interrupted or not, and so is a plan too long to be compared change by change.
    [TestMethod]
    [DataRow("module.this.azurerm_subnet.d", "Delete", 0, DisplayName = "a change nobody approved")]
    [DataRow("module.this.azurerm_subnet.b", "Update", 0, DisplayName = "another action on an approved address")]
    [DataRow("module.this.azurerm_subnet.b", "Delete", 3, DisplayName = "a list cut short")]
    public async Task AnApplyInterruptedPartway_IsRefused_WhenItsPlanHoldsMoreThanWhatIsLeft(string address, string action, int omitted)
    {
        // Given
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true, Approved);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint, Approved));
        await SendAsync(context => Steps(context).InterruptAsync(applied.Group, InstanceWorkflow.Keys.Apply));

        // When
        var resumed = await StartApplyAsync(applied, "sha256:other", [new(address, action)], omitted);

        // Then
        Assert.IsFalse(resumed);
        Assert.Contains("interrupted when its worker went away", (await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply)).Error!);
    }

    // Why: without an interruption nothing of the approved plan was applied, so a smaller plan means something outside
    // Lembos did part of it, which nobody approved either.
    [TestMethod]
    public async Task AnApplyNeverStarted_IsRefused_EvenForLessThanWasApproved()
    {
        // Given
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true, Approved);

        // When
        var started = await StartApplyAsync(applied, "sha256:smaller", [new("module.this.azurerm_subnet.b", "Delete")]);

        // Then
        Assert.IsFalse(started);
        Assert.Contains("outside Lembos", (await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply)).Error!);
    }

    [TestMethod]
    public async Task TheApplyAndItsOutputs_RecordWhatStandsOnTheInstance_AsMadeByTheGroup()
    {
        // Given
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true);

        // When
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint));
        await SendAsync(context => Steps(context).CompleteAsync(applied.Group, InstanceWorkflow.Keys.Apply));
        await SendAsync(context => new RecordOutputsCommandHandler(
                new GroupExecutionRepository(context), new WorkflowRepository(context), new WorkloadInstanceRepository(context),
                new EnvironmentInstanceRepository(context), new EnvironmentRepository(context), new BlueprintRepository(context),
                new ExecutionTargetRepository(context), DeliveryScenario.Inputs(context), new StepTranscriptRecorder(_store),
                new TestPrincipal(null))
            .Handle(
                new RecordOutputsCommand(
                    applied.Group, InstanceWorkflow.Keys.Outputs, """{"endpoint":"db.internal","password":"vault:x"}""",
                    ["password"],
                    OutputTypes:
                    [
                        new OutputTypeInput("endpoint", """{ "type": "string" }"""),
                        new OutputTypeInput("password", "not a schema"),
                        new OutputTypeInput("absent", """{"type":"number"}""")
                    ]),
                CancellationToken.None)
            .AsTask());

        // Then
        var outputs = await StepAsync(applied.Group, InstanceWorkflow.Keys.Outputs);
        Assert.AreEqual(new ReadOutputsReport(["endpoint", "password"], ["password"]), outputs.Report);

        await using var reading = _database.NewContext();
        var instance = (await new WorkloadInstanceRepository(reading).GetAsync(applied.Placement.Id))!;
        Assert.AreEqual(EntityRef.To(AutomationEntityTypes.GroupExecution, applied.Group), instance.Deployment!.MadeBy);
        Assert.AreEqual("""{"endpoint":"db.internal","password":"vault:x"}""", instance.Deployment.Outputs);

        // Each reported type is kept for an output it published, written as a schema; one for an output it did not
        // publish, or that is no schema, is not.
        Assert.AreEqual("""{"type":"string"}""", instance.Deployment.OutputTypes!.Single(type => type.Key == "endpoint").Value);
        Assert.HasCount(1, instance.Deployment.OutputTypes!);
        Assert.AreEqual(HealthStatus.Healthy, instance.Observed.Health);

        // And what it was applied with: the values the first step worked out, which its drift is compared against.
        var resolve = Assert.IsInstanceOfType<ResolveConfigurationReport>(
            (await StepAsync(applied.Group, InstanceWorkflow.Keys.Resolve)).Report);
        Assert.IsNotNull(resolve.Inputs);
        Assert.AreEqual(resolve.Inputs.ValuesJson, instance.Deployment.InputsJson);
        Assert.IsFalse((await new GroupExecutionRepository(reading).GetAsync(applied.Group))!.HoldsInstance);
    }

    // Why: before any drift check, an instance's What stands shows what its deployment left. Each resource the state holds
    // is kept with what the apply did to it: without the mark, the page could not say which ones the deployment changed.
    [TestMethod]
    public async Task WhatTheStateHoldsOnceApplied_IsKept_EachMarkedWithWhatTheApplyDidToIt()
    {
        // Given
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint));
        await SendAsync(context => RecordApplyAsync(context, new RecordApplyCommand(
            applied.Group, InstanceWorkflow.Keys.Apply, [new AppliedChangeInput("aws_s3_bucket.logs", "Create", "Done", 3)])));

        // When
        await SendAsync(context => RecordOutputsAsync(context, new RecordOutputsCommand(
            applied.Group, InstanceWorkflow.Keys.Outputs, "{}", [],
            Standing:
            [
                new StandingResourceInput("aws_s3_bucket.logs", """{"bucket":"logs"}"""),
                new StandingResourceInput("aws_kms_key.this", """{"enabled":true}""", ["policy", "policy"])
            ],
            StandingOmitted: 1)));

        // Then
        Assert.AreEqual(
            new ReadOutputsReport(
                [], [],
                [
                    new StandingResource("aws_kms_key.this", """{"enabled":true}""", ["policy"]),
                    new StandingResource("aws_s3_bucket.logs", """{"bucket":"logs"}""")
                ],
                StandingOmitted: 1),
            (await StepAsync(applied.Group, InstanceWorkflow.Keys.Outputs)).Report);

        await using var reading = _database.NewContext();
        var drift = await new GetWorkloadInstanceDriftQueryHandler(
                new WorkloadInstanceRepository(reading), new GroupExecutionRepository(reading), DeliveryScenario.Inputs(reading),
                new BlueprintRepository(reading))
            .Handle(new GetWorkloadInstanceDriftQuery(applied.Placement.Id), CancellationToken.None);
        var standing = drift!.Deployed!.Standing!;
        Assert.AreEqual(ChangeAction.Create, standing.Single(resource => resource.Address == "aws_s3_bucket.logs").Action);
        Assert.IsNull(standing.Single(resource => resource.Address == "aws_kms_key.this").Action);
        Assert.AreEqual(1, drift.Deployed.StandingOmitted);
    }

    // Why: an apply that stopped part of the way left some resources made and others not. The step keeps, with its failure,
    // what it did to each, so a reader knows what stands before trying again; the worker retrying the write keeps it once.
    [TestMethod]
    public async Task AnApplyThatFailedPartOfTheWay_KeepsWhatItDidToEachResource_AndItIsRead()
    {
        // Given
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint));
        var command = new RecordApplyCommand(
            applied.Group, InstanceWorkflow.Keys.Apply,
            [
                new AppliedChangeInput("aws_db_instance.main", "Replace", "Failed", 52),
                new AppliedChangeInput("aws_s3_bucket.logs", "Create", "Done", 3),
                new AppliedChangeInput("aws_sqs_queue.jobs", "Create", "NotReached")
            ],
            Omitted: 1,
            Error: "terraform apply failed.");

        // When
        await SendAsync(context => RecordApplyAsync(context, command));
        await SendAsync(context => RecordApplyAsync(context, command));

        // Then
        var apply = await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply);
        Assert.AreEqual(StepStatus.Failed, apply.Status);
        Assert.AreEqual("terraform apply failed.", apply.Error);
        Assert.AreEqual(
            new ApplyReport(
                [
                    new AppliedChange("aws_db_instance.main", ChangeAction.Replace, ChangeOutcome.Failed, 52),
                    new AppliedChange("aws_s3_bucket.logs", ChangeAction.Create, ChangeOutcome.Done, 3),
                    new AppliedChange("aws_sqs_queue.jobs", ChangeAction.Create, ChangeOutcome.NotReached)
                ],
                Omitted: 1),
            apply.Report);

        var read = (await ReadAsync(applied, Reviewer)).Executions
            .SelectMany(execution => execution.Steps)
            .Single(step => step.StepKey == InstanceWorkflow.Keys.Apply);
        var report = Assert.IsInstanceOfType<ApplyReportDto>(read.Report);
        Assert.AreEqual(new AppliedChangeDto("aws_s3_bucket.logs", ChangeAction.Create, ChangeOutcome.Done, 3), report.Changes![1]);
        Assert.AreEqual(1, report.Omitted);
    }

    // Why: only the step that changes an instance reports what it did to each resource; recorded against another step,
    // the report would be read as something it is not.
    [TestMethod]
    public async Task WhatAnApplyDid_IsRecordedOnlyOnAnApplyOrADestroy()
    {
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true);

        await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => SendAsync(context => RecordApplyAsync(
            context, new RecordApplyCommand(applied.Group, InstanceWorkflow.Keys.Plan, []))));
    }

    // ── Cancel ──

    [TestMethod]
    public async Task ACancel_WhileTheApprovalWaits_EndsTheGroupAtOnce()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        await PlannedAsync(applied, hasChanges: true);

        // When
        await SendAsync(context => Acts(context, Reviewer).CancelAsync(applied.Group, "Wrong version."));

        // Then
        await using var reading = _database.NewContext();
        var group = (await new GroupExecutionRepository(reading).GetAsync(applied.Group))!;
        Assert.AreEqual(StepStatus.Cancelled, group.Status);
        Assert.AreEqual("Wrong version.", group.CancellationReason);
    }

    [TestMethod]
    public async Task ACancel_WhileTheApplyRuns_WaitsForTheWorker_ThatEndsTheGroup()
    {
        // Given
        var applied = await AppliedAsync();
        await PlannedAsync(applied, hasChanges: true);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint));

        // When
        await SendAsync(context => Acts(context, Reviewer).CancelAsync(applied.Group, "Wrong version."));

        // Then: still running until the worker says the tool stopped
        Assert.AreEqual(StepStatus.Running, (await StepAsync(applied.Group, InstanceWorkflow.Keys.Apply)).Status);

        await SendAsync(context => new MarkGroupCancelledCommandHandler(
                new GroupExecutionRepository(context), new StepTranscriptRecorder(_store), new TestPrincipal(null))
            .Handle(new MarkGroupCancelledCommand(applied.Group, InstanceWorkflow.Keys.Apply), CancellationToken.None)
            .AsTask());

        await using var reading = _database.NewContext();
        var group = (await new GroupExecutionRepository(reading).GetAsync(applied.Group))!;
        Assert.AreEqual(StepStatus.Cancelled, group.Status);
        Assert.AreEqual("Cancelled: Wrong version.", group.FindStep(InstanceWorkflow.Keys.Apply)!.Reason);
    }

    // ── Retry ──

    // Why: a person's retry plans and asks for approval again on the new plan. Reopening only the apply would apply a
    // plan nobody approved.
    [TestMethod]
    public async Task ARetry_OpensTheNextAttempt_AndRunsTheRejectedGroupAgainFromItsPlan()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        await PlannedAsync(applied, hasChanges: true);
        await SendAsync(context => Acts(context, Reviewer).RejectAsync(applied.Group, applied.Policy, "Not now."));
        await AdvanceAsync(applied.WorkflowId);

        // When
        await SendAsync(context => Acts(context, Reviewer).RetryAsync(applied.WorkflowId, Provisions(context)));

        // Then
        await using var reading = _database.NewContext();
        var workflow = (await new WorkflowRepository(reading).GetAsync(applied.WorkflowId))!;
        Assert.AreEqual(2, workflow.LatestAttempt!.Sequence);

        var group = (await new GroupExecutionRepository(reading).ListForAttemptAsync(applied.WorkflowId, 2)).Single();
        Assert.IsTrue(group.IsReached);
        Assert.IsTrue(group.HoldsInstance);
        Assert.AreEqual(StepStatus.Pending, group.FindStep(InstanceWorkflow.Keys.Plan)!.Status);
    }

    private const string Subnet = "module.this.azurerm_subnet.a";
    private const string SubnetId = "/subscriptions/s/resourceGroups/g/providers/Microsoft.Network/virtualNetworks/v/subnets/a";

    /// <summary>
    /// The apply ends failed making the subnet, which it found standing outside the state where
    /// <paramref name="existingId"/> is given, and the attempt ends with it.
    /// </summary>
    private async Task FoundStandingAsync(Applied applied, string? existingId = SubnetId, int attempt = 1)
    {
        await SendAsync(context => RecordApplyAsync(context, new RecordApplyCommand(
            applied.Group, InstanceWorkflow.Keys.Apply,
            [new AppliedChangeInput(Subnet, "Create", "Failed", Error: existingId is null ? "SkuNotAvailable" : "already exists", ExistingId: existingId)],
            Error: "terraform apply failed.")));

        // What the worker does once its apply failed: every step it did not reach is ended, so the attempt ends.
        await using (var reading = _database.NewContext())
        {
            var open = (await new GroupExecutionRepository(reading).GetAsync(applied.Group))!.Steps
                .Where(step => !step.IsEnded)
                .Select(step => step.StepKey)
                .ToList();

            foreach (var key in open)
            {
                await SendAsync(context => new MarkWorkflowStepInactiveCommandHandler(
                        new WorkflowStepMoves(
                            new GroupExecutionRepository(context), new WorkflowRepository(context), new TestPrincipal(null)))
                    .Handle(new MarkWorkflowStepInactiveCommand(applied.Group, key, "The apply failed."), CancellationToken.None)
                    .AsTask());
            }
        }

        await AdvanceAsync(applied.WorkflowId, attempt);
    }

    // Why: a worker killed during the apply left the subnet made and the state without it, and every retry failed on
    // "already exists". Adopting it, the next attempt imports it, so the plan shows the import for approval (finding 38
    // of the AKS install test of 1.0.0).
    [TestMethod]
    public async Task ARetryThatAdopts_ImportsWhatAnInterruptedTryWasMaking()
    {
        // Given
        var applied = await AppliedAsync();
        PlannedChangeInput[] making = [new(Subnet, "Create")];
        await PlannedAsync(applied, hasChanges: true, making);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint, making));
        await SendAsync(context => Steps(context).InterruptAsync(applied.Group, InstanceWorkflow.Keys.Apply));
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint, making));
        await FoundStandingAsync(applied);

        // When
        await SendAsync(context => Acts(context, Reviewer).RetryAsync(applied.WorkflowId, Provisions(context), [Subnet]));

        // Then
        await using var reading = _database.NewContext();
        var group = (await new GroupExecutionRepository(reading).ListForAttemptAsync(applied.WorkflowId, 2)).Single();
        Assert.AreEqual(new ResourceImport(Subnet, SubnetId), group.Imports.Single());
    }

    // Why: what stands under the same name may be someone else's. Adopted, it would be under this instance, and its
    // teardown would destroy it, so only what earlier work at the instance was making is adopted.
    [TestMethod]
    public async Task ARetryThatAdopts_IsRefused_ForWhatNoEarlierWorkAtTheInstanceWasMaking()
    {
        // Given
        var applied = await AppliedAsync();
        PlannedChangeInput[] making = [new(Subnet, "Create")];
        await PlannedAsync(applied, hasChanges: true, making);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint, making));
        await FoundStandingAsync(applied);

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => SendAsync(context =>
            Acts(context, Reviewer).RetryAsync(applied.WorkflowId, Provisions(context), [Subnet])));

        // Then
        Assert.Contains("Lembos did not make what stands", refused.Message);
    }

    /// <summary>The apply of <paramref name="applied"/> interrupted while it made the subnet, which it then found standing.</summary>
    private async Task InterruptedMakingItAsync(Applied applied)
    {
        PlannedChangeInput[] making = [new(Subnet, "Create")];
        await PlannedAsync(applied, hasChanges: true, making);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint, making));
        await SendAsync(context => Steps(context).InterruptAsync(applied.Group, InstanceWorkflow.Keys.Apply));
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint, making));
        await FoundStandingAsync(applied);
    }

    /// <summary>The run as its page reads it, at its latest attempt.</summary>
    private async Task<WorkflowDto> ReadAsync(Guid workflowId)
    {
        await using var reading = _database.NewContext();
        var workflow = (await new WorkflowRepository(reading).GetAsync(workflowId))!;
        return (await DeliveryScenario.Details(reading).ReadAsync(workflow, attempt: null, CancellationToken.None))!;
    }

    // Why: the run's page suggests what a retry accepts, by the same rule. A suggestion the retry then refused, or a
    // resource the page said nothing about, would leave a person guessing which button is safe (finding 38).
    [TestMethod]
    public async Task AFailedRun_SuggestsAdopting_WhatAnInterruptedTryWasMaking()
    {
        // Given
        var applied = await AppliedAsync();
        await InterruptedMakingItAsync(applied);

        // When
        var read = await ReadAsync(applied.WorkflowId);

        // Then
        Assert.AreEqual(NextStepAction.Adopt, read.NextStep!.Action);
        Assert.AreEqual(applied.WorkflowId, read.NextStep.WorkflowId);
        var step = read.NextStep.Resources.Single();
        Assert.AreEqual(Subnet, step.Address);
        Assert.AreEqual(SubnetId, step.ExistingId);
        Assert.AreEqual(AdoptionChoice.Adopt, step.Choice);
        Assert.IsNull(step.Reason);
    }

    [TestMethod]
    public async Task AFailedRun_SuggestsNeither_ForWhatNoEarlierWorkWasMaking_AndSaysWhy()
    {
        // Given
        var applied = await AppliedAsync();
        PlannedChangeInput[] making = [new(Subnet, "Create")];
        await PlannedAsync(applied, hasChanges: true, making);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint, making));
        await FoundStandingAsync(applied);

        // When
        var read = await ReadAsync(applied.WorkflowId);

        // Then
        Assert.AreEqual(NextStepAction.Retry, read.NextStep!.Action);
        var step = read.NextStep.Resources.Single();
        Assert.AreEqual(AdoptionChoice.Neither, step.Choice);
        Assert.Contains("Lembos did not make what stands", step.Reason!);
    }

    // Why: a create the cloud failed can leave the resource standing, and the cloud may still remove it on its own
    // (finding 38: a PostgreSQL server Azure had not yet removed). The page offers a plain retry first, or a replace.
    [TestMethod]
    public async Task AFailedRun_SuggestsRetryingOrReplacing_WhatAnEarlierFailedCreateLeft()
    {
        // Given: the first apply's create fails with nothing standing; the retry's apply finds it standing.
        var applied = await AppliedAsync();
        PlannedChangeInput[] making = [new(Subnet, "Create")];
        await PlannedAsync(applied, hasChanges: true, making);
        Assert.IsTrue(await StartApplyAsync(applied, Fingerprint, making));
        await FoundStandingAsync(applied, existingId: null);
        await SendAsync(context => Acts(context, Reviewer).RetryAsync(applied.WorkflowId, Provisions(context)));

        Guid second;
        await using (var reading = _database.NewContext())
            second = (await new GroupExecutionRepository(reading).ListForAttemptAsync(applied.WorkflowId, 2)).Single().Id;

        var retried = applied with { Group = second };
        await PlannedAsync(retried, hasChanges: true, making);
        Assert.IsTrue(await StartApplyAsync(retried, Fingerprint, making));
        await FoundStandingAsync(retried, attempt: 2);

        // When
        var read = await ReadAsync(applied.WorkflowId);

        // Then
        Assert.AreEqual(NextStepAction.Adopt, read.NextStep!.Action);
        Assert.AreEqual(AdoptionChoice.RetryOrReplace, read.NextStep.Resources.Single().Choice);
    }

    [TestMethod]
    public async Task ARetryThatReplaces_ImportsTheResource_AndMarksItReplaced()
    {
        // Given
        var applied = await AppliedAsync();
        await InterruptedMakingItAsync(applied);

        // When
        await SendAsync(context => Acts(context, Reviewer).RetryAsync(applied.WorkflowId, Provisions(context), replace: [Subnet]));

        // Then
        await using var reading = _database.NewContext();
        var group = (await new GroupExecutionRepository(reading).ListForAttemptAsync(applied.WorkflowId, 2)).Single();
        Assert.AreEqual(new ResourceImport(Subnet, SubnetId, Replace: true), group.Imports.Single());
    }

    [TestMethod]
    public async Task ARetry_ThatAdoptsAndReplacesOneAddress_IsRefused()
    {
        // Given
        var applied = await AppliedAsync();
        await InterruptedMakingItAsync(applied);

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => SendAsync(context =>
            Acts(context, Reviewer).RetryAsync(applied.WorkflowId, Provisions(context), [Subnet], [Subnet])));

        // Then
        Assert.Contains("not both", refused.Message);
    }

    [TestMethod]
    public async Task ARetry_WhileTheAttemptRuns_IsRefused()
    {
        // Given
        var applied = await AppliedAsync();

        // When / Then
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => SendAsync(context =>
            Acts(context, applied.Scenario.ActorId).RetryAsync(applied.WorkflowId, Provisions(context))));
        Assert.Contains("still running", refused.Message);
    }

    // ── Refused at once ──

    // Why: before-deploy policy is asked once when a person asks for the apply, before anything is planned. A verdict that
    // blocks refuses the request, so the person learns it now and nothing is left behind that can neither plan nor apply.
    [TestMethod]
    public async Task ABeforeDeployPolicyThatBlocks_RefusesTheApply_AndRecordsNothing()
    {
        // Given
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placement = await PlaceResourceAsync(scenario);
        await SeedPolicyAsync(scenario, PolicyEvaluationPhase.BeforeDeploy, blocks: true);

        // When / Then
        await using var writing = _database.NewContext();
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(
            () => Provisions(writing).MakeApplyAsync(
                ProvisionWorkflow.For(ResourceOf(scenario), [GroupOf(scenario, placement)], scenario.ActorId), scenario.ActorId,
                CancellationToken.None).AsTask());
        Assert.Contains("Blocked by policy", refused.Message);
        Assert.IsEmpty(writing.ChangeTracker.Entries<Workflow>());
    }

    // Why: a retry is a person asking again. A before-deploy policy published since that blocks the work refuses it at once,
    // rather than opening an attempt whose every plan fails at its policy step.
    [TestMethod]
    public async Task ARetry_IsRefused_WhereABeforeDeployPolicyPublishedSinceBlocks()
    {
        // Given
        var applied = await AppliedAsync(approvalPolicy: true);
        await PlannedAsync(applied, hasChanges: true);
        await SendAsync(context => Acts(context, Reviewer).RejectAsync(applied.Group, applied.Policy, "Not now."));
        await AdvanceAsync(applied.WorkflowId);
        await SeedPolicyAsync(applied.Scenario, PolicyEvaluationPhase.BeforeDeploy, blocks: true);

        // When
        var refused = await Assert.ThrowsExactlyAsync<OrchestratorDomainException>(() => SendAsync(context =>
            Acts(context, Reviewer).RetryAsync(applied.WorkflowId, Provisions(context))));

        // Then
        Assert.Contains("Blocked by policy", refused.Message);
        await using var reading = _database.NewContext();
        Assert.AreEqual(1, (await new WorkflowRepository(reading).GetAsync(applied.WorkflowId))!.LatestAttempt!.Sequence);
    }

    // ── Helpers ──

    private const string Fingerprint = "sha256:approved";

    /// <summary>The approval policy's name as its verdict records it, which is how the step names it.</summary>
    private const string SecondPairOfEyes = "default/second-pair-of-eyes";

    /// <param name="Policy">The policy that asks people to agree, where one does: an approval names it.</param>
    private sealed record Applied(DeliveryScenario Scenario, WorkloadInstance Placement, Guid WorkflowId, Guid Group, Guid Policy);

    private static EntityRef ResourceOf(DeliveryScenario scenario) => EntityRef.To(CatalogEntityTypes.Resource, scenario.Resource.Id);

    private static ProvisionStepGroup GroupOf(DeliveryScenario scenario, WorkloadInstance placement) =>
        new(InstanceType.Resource,
            placement.ToRef(),
            EntityRef.To(DeliveryEntityTypes.Environment, scenario.Environment.Id),
            scenario.SlotName,
            Core.Infrastructure.BlueprintToolType.Terraform,
            scenario.BlueprintVersionRef(),
            environmentVersionRef: null,
            specVersionRef: null);

    private static InstanceWorkflowStarter Provisions(OrchestratorDbContext context) =>
        new(new WorkflowRepository(context), new GroupExecutionRepository(context),
            DeliveryScenario.PolicyCheck(context));

    /// <summary>
    /// An apply of the scenario's resource in its slot, made by the starter: its group reached, since an apply has no
    /// gate.
    /// </summary>
    /// <param name="approvers">How many people the approval policy asks for.</param>
    /// <param name="scope">Whose members the approval policy asks.</param>
    /// <param name="reviewerApproves">Whether the team's reviewer holds the approve permission.</param>
    private async Task<Applied> AppliedAsync(
        bool approvalPolicy = false,
        bool blockingPolicy = false,
        bool preDeployApprovalPolicy = false,
        int approvers = 1,
        ApproverScope scope = ApproverScope.OwningGroupAndAbove,
        bool reviewerApproves = true)
    {
        var scenario = await DeliveryScenario.SeedAsync(_database);
        var placement = await PlaceResourceAsync(scenario);

        // A member of the team that owns the resource, who may approve its plans: so the approval asked has somebody
        // other than whoever asked to give it.
        Reviewer = await DeliveryScenario.SeedApproverAsync(_database.Context, scenario.OwnerId, "Grace", reviewerApproves);

        var asking = Guid.Empty;

        if (approvalPolicy)
            asking = await SeedPolicyAsync(scenario, PolicyEvaluationPhase.OnPlan, blocks: false, approvers, scope);
        if (blockingPolicy)
            await SeedPolicyAsync(scenario, PolicyEvaluationPhase.OnPlan, blocks: true);
        if (preDeployApprovalPolicy)
            asking = await SeedPolicyAsync(scenario, PolicyEvaluationPhase.BeforeDeploy, blocks: false);

        await using var writing = _database.NewContext();
        var workflow = await Provisions(writing).MakeApplyAsync(
            ProvisionWorkflow.For(ResourceOf(scenario), [GroupOf(scenario, placement)], scenario.ActorId), scenario.ActorId,
            CancellationToken.None);
        await writing.SaveChangesAsync();

        await using var reading = _database.NewContext();
        var group = await reading.GroupExecutions.SingleAsync(execution => execution.WorkflowId == workflow.Id);

        return new Applied(scenario, placement, workflow.Id, group.Id, asking);
    }

    /// <summary>The group group's plan half, as the worker reports it, up to and with its policy step.</summary>
    private async Task PlannedAsync(
        Applied applied, bool hasChanges, IReadOnlyList<PlannedChangeInput>? changes = null, int omitted = 0)
    {
        await SendAsync(context => new ResolveInstanceConfigurationCommandHandler(
                new GroupExecutionRepository(context), new WorkflowRepository(context), new EnvironmentRepository(context),
                new EnvironmentInstanceRepository(context), new WorkloadInstanceRepository(context), new ComponentRepository(context), new ResourceRepository(context),
                new BlueprintRepository(context), new ExecutionTargetRepository(context), new ArtifactRepository(context),
                DeliveryScenario.Inputs(context), new TestPrincipal(null))
            .Handle(new ResolveInstanceConfigurationCommand(applied.Group, InstanceWorkflow.Keys.Resolve), CancellationToken.None)
            .AsTask());
        await SendAsync(context => Steps(context).CompleteAsync(applied.Group, InstanceWorkflow.Keys.Init));
        await SendAsync(context => new RecordPlanCommandHandler(
                new GroupExecutionRepository(context), new WorkflowRepository(context), new StepTranscriptRecorder(_store),
                new TestPrincipal(null))
            .Handle(
                new RecordPlanCommand(
                    applied.Group, InstanceWorkflow.Keys.Plan, hasChanges, 1, 0, 0, Fingerprint, Changes: changes, Omitted: omitted),
                CancellationToken.None)
            .AsTask());
        await AskPolicyAsync(applied);
    }

    /// <summary>The group's policy step asked, as the worker's activity asks it, and delivered again when retried.</summary>
    private Task AskPolicyAsync(Applied applied) =>
        SendAsync(context => new EvaluateInstancePolicyCommandHandler(
                new GroupExecutionRepository(context), new WorkflowRepository(context), DeliveryScenario.PolicyCheck(context),
                DeliveryScenario.Approvers(context), new TestPrincipal(null))
            .Handle(new EvaluateInstancePolicyCommand(applied.Group, InstanceWorkflow.Keys.Policy), CancellationToken.None)
            .AsTask());

    private Task RecordApplyAsync(OrchestratorDbContext context, RecordApplyCommand command) =>
        new RecordApplyCommandHandler(
                new GroupExecutionRepository(context), new WorkflowRepository(context), new StepTranscriptRecorder(_store),
                new TestPrincipal(null))
            .Handle(command, CancellationToken.None)
            .AsTask();

    private Task RecordOutputsAsync(OrchestratorDbContext context, RecordOutputsCommand command) =>
        new RecordOutputsCommandHandler(
                new GroupExecutionRepository(context), new WorkflowRepository(context), new WorkloadInstanceRepository(context),
                new EnvironmentInstanceRepository(context), new EnvironmentRepository(context), new BlueprintRepository(context),
                new ExecutionTargetRepository(context), DeliveryScenario.Inputs(context), new StepTranscriptRecorder(_store),
                new TestPrincipal(null))
            .Handle(command, CancellationToken.None)
            .AsTask();

    private async Task<bool> StartApplyAsync(
        Applied applied, string plannedChanges, IReadOnlyList<PlannedChangeInput>? changes = null, int omitted = 0)
    {
        await using var context = _database.NewContext();

        var started = await new StartApplyCommandHandler(
                new GroupExecutionRepository(context), new WorkflowRepository(context), new ArtifactRepository(context),
                new StepTranscriptRecorder(_store), new TestPrincipal(null))
            .Handle(
                new StartApplyCommand(applied.Group, InstanceWorkflow.Keys.Apply, plannedChanges, changes, omitted),
                CancellationToken.None);

        await context.SaveChangesAsync();
        return started;
    }

    private Task AdvanceAsync(Guid workflowId, int attempt = 1) =>
        SendAsync(context => new AdvanceWorkflowCommandHandler(
                new WorkflowRepository(context), new GroupExecutionRepository(context),
                new CheckedSubjectResolver(
                    new ExecutionTargetRepository(context), new CredentialRepository(context), new BlueprintRepository(context)),
                new SourceInterfaceRepository(context), new WorkloadInstanceRepository(context),
                new EnvironmentInstanceRepository(context), new TestPrincipal(null))
            .Handle(new AdvanceWorkflowCommand(workflowId, attempt), CancellationToken.None)
            .AsTask());

    private async Task<WorkloadInstance> PlaceResourceAsync(DeliveryScenario scenario)
    {
        var placement = WorkloadInstance.For(
            InstanceType.Resource,
            ResourceOf(scenario),
            scenario.Environment.ToRef(),
            scenario.SlotInstance.Id,
            scenario.SlotName,
            new DesiredState(scenario.BlueprintVersionRef(), null, null, null, null),
            scenario.OwnerId,
            scenario.ActorId);

        _database.Context.WorkloadInstances.Add(placement);
        await _database.Context.SaveChangesAsync();
        return placement;
    }

    /// <summary>
    /// A policy at <paramref name="phase"/>: one that blocks every Terraform apply, or one that asks
    /// <paramref name="approvers"/> people from <paramref name="scope"/> to agree to it. Returns the policy.
    /// </summary>
    private async Task<Guid> SeedPolicyAsync(
        DeliveryScenario scenario,
        PolicyEvaluationPhase phase,
        bool blocks,
        int approvers = 1,
        ApproverScope scope = ApproverScope.OwningGroupAndAbove,
        string? name = null)
    {
        var policy = TestData.Policy(
            scenario.OwnerId, scenario.ActorId, name ?? (blocks ? "charts-only" : "second-pair-of-eyes"), PolicyCategory.ReleaseGuard);

        policy.PublishNewVersion(
            "1", PolicyEnforcement.Enforce, phase,
            [
                blocks
                    ? PolicyRule.Equals(PolicyFact.InstanceTool, "helm", "Only charts are applied here.")
                    : PolicyRule.Equals(PolicyFact.InstanceTool, "terraform", "A module is applied.")
            ],
            null, null, scenario.ActorId,
            approvalRequirement: blocks ? null : new PolicyApprovalRequirement(approvers, scope));

        _database.Context.Policies.Add(policy);
        await _database.Context.SaveChangesAsync();
        return policy.Id;
    }

    private StepSender Steps(OrchestratorDbContext context) => new(context, _store);

    /// <summary>The apply's workflow as the person <paramref name="viewerId"/>, holding <paramref name="held"/>, reads it.</summary>
    private async Task<WorkflowDto> ReadAsync(Applied applied, Guid viewerId, params Permission[] held)
    {
        await using var reading = _database.NewContext();
        var principal = new TestPrincipal(viewerId) { Permissions = held };

        return (await new GetWorkflowQueryHandler(new WorkflowRepository(reading), DeliveryScenario.Details(reading, principal), DeliveryScenario.ActivitySubjects(reading, principal))
            .Handle(new GetWorkflowQuery(applied.WorkflowId), CancellationToken.None))!;
    }

    private static StepExecutionDto ApprovalOf(WorkflowDto read) =>
        read.Executions.SelectMany(execution => execution.Steps).Single(step => step.StepKey == InstanceWorkflow.Keys.Policy);

    /// <summary>The row of a policy step's approvals for one policy.</summary>
    private static ApprovalOwedDto Row(StepExecutionDto step, Guid policyId) =>
        Assert.IsInstanceOfType<EvaluatePolicyReportDto>(step.Report).Approvals!.Owed.Single(row => row.PolicyId == policyId);

    /// <summary>What the reader may do on one policy's row: approve, and reject.</summary>
    private static (bool CanApprove, bool CanReject) RowActs(StepExecutionDto step, Guid policyId)
    {
        var row = Row(step, policyId);
        return (row.CanApprove, row.CanReject);
    }

    /// <summary>
    /// A lead in a group above the team that owns the scenario's work, holding the approve permission: they stand above
    /// the owning group.
    /// </summary>
    private async Task<Guid> LeadAboveAsync(DeliveryScenario scenario) =>
        await DeliveryScenario.SeedApproverAsync(
            _database.Context, await scenario.SeedGroupAboveAsync(_database.Context), "Root Lead");

    private static GroupActsSender Acts(OrchestratorDbContext context, Guid actorId, TestOwnershipGuard? guard = null) =>
        new(context, actorId, guard ?? new TestOwnershipGuard());

    private async Task<StepExecution> StepAsync(Guid groupExecutionId, string stepKey)
    {
        await using var reading = _database.NewContext();
        return (await new GroupExecutionRepository(reading).GetAsync(groupExecutionId))!.FindStep(stepKey)!;
    }

    /// <summary>One request, committed as the pipeline commits it.</summary>
    private async Task SendAsync(Func<OrchestratorDbContext, Task> handle)
    {
        await using var context = _database.NewContext();
        await handle(context);
        await context.SaveChangesAsync();
    }

    private sealed class StepSender(OrchestratorDbContext context, TranscriptStore store)
    {
        public Task CompleteAsync(Guid groupExecutionId, string stepKey) =>
            new CompleteWorkflowStepCommandHandler(
                    new GroupExecutionRepository(context), new WorkflowRepository(context), new StepTranscriptRecorder(store),
                    new TestPrincipal(null))
                .Handle(new CompleteWorkflowStepCommand(groupExecutionId, stepKey), CancellationToken.None).AsTask();

        public Task InterruptAsync(Guid groupExecutionId, string stepKey, DateTimeOffset? retryAt = null) =>
            new InterruptWorkflowStepCommandHandler(
                    new WorkflowStepMoves(
                        new GroupExecutionRepository(context), new WorkflowRepository(context), new TestPrincipal(null)))
                .Handle(new InterruptWorkflowStepCommand(groupExecutionId, stepKey, retryAt), CancellationToken.None).AsTask();
    }

    /// <summary>What a person does to a group, sent through its handler as <paramref name="actorId"/>.</summary>
    private sealed class GroupActsSender(OrchestratorDbContext context, Guid actorId, TestOwnershipGuard guard)
    {
        private GroupExecutionRepository Executions => new(context);

        private WorkflowRepository Workflows => new(context);

        private WorkloadInstanceRepository WorkloadInstances => new(context);

        private SubjectRepositories Subjects => new(
            new ComponentRepository(context), new ResourceRepository(context), new EnvironmentInstanceRepository(context));

        private TestPrincipal Principal => new(actorId);

        public Task ApproveAsync(Guid groupExecutionId, Guid policyId) => DecideAsync(groupExecutionId, policyId, "Approve", null);

        public Task RejectAsync(Guid groupExecutionId, Guid policyId, string reason) =>
            DecideAsync(groupExecutionId, policyId, "Reject", reason);

        private Task DecideAsync(Guid groupExecutionId, Guid policyId, string decision, string? reason) =>
            new DecideWorkflowStepCommandHandler(
                    Executions,
                    Workflows,
                    Subjects,
                    new ReleaseHoldCheck(new InstanceSpecRepository(context), new EnvironmentRepository(context)),
                    DeliveryScenario.Approvers(context),
                    guard,
                    Principal)
                .Handle(
                    new DecideWorkflowStepCommand(
                        groupExecutionId, InstanceWorkflow.Keys.Policy, [new PolicyDecisionInput(policyId, decision)], Reason: reason),
                    CancellationToken.None)
                .AsTask();

        public Task CancelAsync(Guid groupExecutionId, string reason) =>
            new CancelGroupExecutionCommandHandler(Executions, Workflows, Subjects, guard, Principal)
                .Handle(new CancelGroupExecutionCommand(groupExecutionId, reason), CancellationToken.None)
                .AsTask();

        public Task RetryAsync(
            Guid workflowId, InstanceWorkflowStarter starter, IReadOnlyList<string>? adopt = null, IReadOnlyList<string>? replace = null) =>
            new RetryWorkflowCommandHandler(Workflows, new EnvironmentRepository(context), Subjects, WorkloadInstances, new StateFileRepository(context), DeliveryScenario.Redeploy(context), guard, starter, Principal)
                .Handle(new RetryWorkflowCommand(workflowId, adopt, replace), CancellationToken.None)
                .AsTask();
    }
}
