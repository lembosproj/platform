using Lembos.Core.Automation;
using Lembos.Core.Delivery;
using Lembos.Core.Governance;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Automation.Workflows;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Delivery;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Tests.Aggregates.Automation.Workflows;

/// <summary>
/// A provision workflow works on one or more instances (ADR012): each provision step group plans, asks policy of its plan
/// and waits in that step for the people policy asks to agree, and applies. A published version's provision first waits
/// for its turn in a gate. A draft version's preview has a group per level that works out the configuration, prepares
/// the workspace, plans, asks for policy verdicts, and changes nothing.
/// </summary>
[TestClass]
public class ProvisionWorkflowTests
{
    private static readonly EntityRef Environment = EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7());
    private static readonly EntityRef Target = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());
    private static readonly Guid Requester = Guid.CreateVersion7();
    private const string Approve = "automation:workflows:approve";

    private static readonly EntityRef Draft = EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7());

    private static ProvisionStepGroup Group(
        InstanceType level = InstanceType.Slot,
        BlueprintToolType tool = BlueprintToolType.Terraform,
        string slot = " EU ") =>
        new(level,
            EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7()),
            Environment,
            slot,
            tool,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()),
            specVersionRef: null);

    private static PreviewStepGroup Preview(
        InstanceType level = InstanceType.Slot,
        BlueprintToolType tool = BlueprintToolType.Terraform,
        string slot = " EU ",
        EntityRef? draft = null) =>
        new(level,
            EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7()),
            Environment,
            slot,
            tool,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            draft ?? Draft);

    /// <summary>A preview of one level, and its group's execution: reached as it is made.</summary>
    private static (DraftVersionPreviewWorkflow Plan, GroupExecution Execution) Planned(PreviewStepGroup? group = null)
    {
        var plan = DraftVersionPreviewWorkflow.For(Environment, [group ?? Preview()], "sha256:draft", createdById: null);
        var execution = new GroupExecution(plan, plan.LatestAttempt!, plan.InstanceStepGroups.Single(), createdById: null);
        return (plan, execution);
    }

    /// <summary>
    /// An apply of one instance, its provision step group reached as it is made and planned, so its policy step is next.
    /// </summary>
    private static (ProvisionWorkflow Apply, GroupExecution Group) Applying(
        BlueprintToolType tool = BlueprintToolType.Terraform,
        bool hasChanges = true)
    {
        var apply = ProvisionWorkflow.For(Environment, [Group(tool: tool)], Requester);
        var group = new GroupExecution(apply, apply.LatestAttempt!, apply.InstanceStepGroups.Single(), Requester);

        group.CompleteStep(InstanceWorkflow.Keys.Resolve,
            new ResolveConfigurationReport(Target, new TerraformContext(new PlatformState(), "env/eu/slot", [])), null);
        group.CompleteStep(InstanceWorkflow.Keys.Init, new InitReport(), null);

        if (tool == BlueprintToolType.Helm)
        {
            group.CompleteStep(InstanceWorkflow.Keys.Render, new RenderReport(), null);
            group.CompleteStep(InstanceWorkflow.Keys.Diff, new DiffReport(hasChanges, hasChanges ? 2 : 0, "sha:diff"), null);
        }
        else
        {
            group.CompleteStep(InstanceWorkflow.Keys.Plan, new PlanReport(hasChanges, 1, 0, 0, "sha:plan"), null);
        }

        return (apply, group);
    }

    /// <summary>What an apply's policy step finds: <paramref name="verdicts"/>, asked at plan time and before-deploy.</summary>
    private static EvaluatePolicyReport Judged(params PolicyEvaluation[] verdicts) =>
        new([PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy], verdicts);

    /// <summary>A policy that asks people to agree, as its verdicts name it.</summary>
    private sealed record Asker(Guid Id, string Name);

    private static readonly Asker FourEyes = new(Guid.CreateVersion7(), "lembos/four-eyes");
    private static readonly Asker OwnersAgree = new(Guid.CreateVersion7(), "lembos/owners-agree");

    /// <summary>
    /// A passing verdict of <paramref name="policy"/>, the four-eyes policy unless named, that asks
    /// <paramref name="approvers"/> people from <paramref name="scope"/> to agree. No scope is the default one.
    /// </summary>
    private static PolicyEvaluation AsksFor(int approvers, Asker? policy = null, ApproverScope? scope = null)
    {
        policy ??= FourEyes;

        return new(policy.Id, Guid.CreateVersion7(), policy.Name, PolicyEvaluationPhase.BeforeDeploy, PolicyEnforcement.Enforce,
            "a second person agrees", PolicyOutcome.Pass, message: null, requiredApprovals: approvers, approverScope: scope);
    }

    private static EvaluatePolicyReport OneApprover => Judged(AsksFor(1));

    /// <summary>Why the domain refuses <paramref name="act"/>, as its refusal says it.</summary>
    private static string Refusal(Action act) => Assert.ThrowsExactly<OrchestratorDomainException>(act).Message;

    // ── Laid out when it is made ──

    [TestMethod]
    public void APreview_IsAPreviewStepGroupPerLevel_WithResolveInitPlanAndPolicy_InThatOrder()
    {
        // Given / When
        var (plan, _) = Planned();

        // Then
        var group = Assert.IsInstanceOfType<PreviewStepGroup>(plan.InstanceStepGroups.Single());
        Assert.AreEqual("slot-eu", group.Key);
        Assert.IsNull(plan.FindGroup(InstanceWorkflow.Keys.Gate));
        Assert.AreSequenceEqual(
            [WorkflowStepType.ResolveConfiguration, WorkflowStepType.Init, WorkflowStepType.Plan, WorkflowStepType.EvaluatePolicy],
            [.. group.Steps.Select(step => step.Type)]);
        Assert.AreSequenceEqual(
            ["", InstanceWorkflow.Keys.Resolve, InstanceWorkflow.Keys.Init, InstanceWorkflow.Keys.Plan],
            [.. group.Steps.Select(step => step.DependsOn.SingleOrDefault() ?? "")]);
        Assert.AreEqual(WorkflowType.DraftVersionPreview, plan.Type);
        Assert.AreEqual(Environment, plan.Subject);
        Assert.AreEqual(Draft, plan.DraftVersionRef);
        Assert.AreEqual("Preview slot eu", group.Label);
    }

    // Why: rendering a chart and comparing it with what is installed changes nothing, so a chart is previewed too. A
    // preview has no step that changes anything, and says so if asked for one.
    [TestMethod]
    public void AChartsPreview_RendersComparesAndAsksPolicy_AndHasNoStepThatChangesAnything()
    {
        // Given / When
        var (plan, _) = Planned(Preview(tool: BlueprintToolType.Helm));

        // Then
        var group = plan.InstanceStepGroups.Single();
        Assert.AreSequenceEqual(
            [
                InstanceWorkflow.Keys.Resolve, InstanceWorkflow.Keys.Init, InstanceWorkflow.Keys.Render, InstanceWorkflow.Keys.Diff,
                InstanceWorkflow.Keys.Policy
            ],
            [.. group.Steps.Select(step => step.Key)]);
        Assert.AreEqual(InstanceWorkflow.Keys.Diff, group.PlanningStep);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => group.ChangingStep);
        Assert.ThrowsExactly<OrchestratorDomainException>(() => group.ReadingStep);
    }

    // Why: a policy step with no policy to ask asked nothing. Drawn as a success, it would read as a check that passed;
    // inactive, it says so, and the work after it still goes on.
    [TestMethod]
    public void APolicyStepNoPolicyAppliesTo_IsInactive_SayingSo_AndTheWorkGoesOn()
    {
        // Given
        var (_, group) = Applying();

        // When
        group.CompletePolicyStep(InstanceWorkflow.Keys.Policy, Judged(), null);
        group.StartStep(InstanceWorkflow.Keys.Apply, null);

        // Then
        var policy = group.FindStep(InstanceWorkflow.Keys.Policy)!;
        Assert.AreEqual(StepStatus.Inactive, policy.Status);
        Assert.AreEqual(GroupExecution.NoPolicyApplies, policy.Reason);
        Assert.AreEqual(Judged(), policy.Report);
        Assert.AreEqual(StepStatus.Running, group.FindStep(InstanceWorkflow.Keys.Apply)!.Status);
    }

    // Why: the change waits for the policy step, which is where the approvals are given. A change step that did not
    // follow it would apply a plan nobody agreed to.
    [TestMethod]
    public void AnApply_IsAGroupPerInstance_ThatPlansAsksPolicyAndApplies_TheChangeAfterThePolicyStep()
    {
        // Given / When
        var apply = ProvisionWorkflow.For(Environment, [Group(), Group(slot: "us")], Requester);

        // Then
        Assert.AreSequenceEqual(["slot-eu", "slot-us"], [.. apply.InstanceStepGroups.Select(group => group.Key)]);
        Assert.HasCount(2, apply.Groups);
        Assert.IsTrue(apply.InstanceStepGroups.All(group => group.DependsOn.Count == 0));
        var group = apply.InstanceStepGroups[0];
        Assert.AreSequenceEqual(
            [
                WorkflowStepType.ResolveConfiguration, WorkflowStepType.Init, WorkflowStepType.Plan, WorkflowStepType.EvaluatePolicy,
                WorkflowStepType.Apply, WorkflowStepType.ReadOutputs
            ],
            [.. group.Steps.Select(step => step.Type)]);
        Assert.AreSequenceEqual([InstanceWorkflow.Keys.Policy], group.FindStep(InstanceWorkflow.Keys.Apply)!.DependsOn);
        Assert.AreEqual("Apply slot eu", group.Label);
    }

    [TestMethod]
    public void AChartsApply_RendersComparesAsksPolicyUpgradesAndReadsItsStatus()
    {
        // Given / When
        var apply = ProvisionWorkflow.For(Environment, [Group(tool: BlueprintToolType.Helm)], Requester);

        // Then
        Assert.AreSequenceEqual(
            [
                InstanceWorkflow.Keys.Resolve, InstanceWorkflow.Keys.Init, InstanceWorkflow.Keys.Render, InstanceWorkflow.Keys.Diff,
                InstanceWorkflow.Keys.Policy, InstanceWorkflow.Keys.Upgrade, InstanceWorkflow.Keys.Status
            ],
            [.. apply.InstanceStepGroups.Single().Steps.Select(step => step.Key)]);
        var group = apply.InstanceStepGroups.Single();
        Assert.AreEqual(InstanceWorkflow.Keys.Diff, group.PlanningStep);
        Assert.AreEqual(InstanceWorkflow.Keys.Upgrade, group.ChangingStep);
        Assert.AreEqual(InstanceWorkflow.Keys.Status, group.ReadingStep);
    }

    // Why: a preview answers what one draft would change in its own environment. Levels of two drafts, or of another
    // environment, would answer a question nobody asked.
    [TestMethod]
    public void AWorkflow_IsRefused_WithNoInstance_AndAPreview_OfTwoDraftsOrAnotherEnvironment()
    {
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ProvisionWorkflow.For(Environment, [], null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => DraftVersionPreviewWorkflow.For(Environment, [], "sha256:draft", null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => DraftVersionPreviewWorkflow.For(
            Environment,
            [Preview(), Preview(slot: "us", draft: EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()))],
            "sha256:draft",
            null));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => DraftVersionPreviewWorkflow.For(
            EntityRef.To(DeliveryEntityTypes.Environment, Guid.CreateVersion7()), [Preview()], "sha256:draft", null));
    }

    // Why: a preview answers for the draft as it was when it was made. Read as current after the draft changed, the
    // publish sheet would show a plan of a draft that is gone.
    [TestMethod]
    public void APreview_AnswersForItsDraft_OnlyWhileTheDraftHoldsWhatItDid()
    {
        // Given
        var group = Preview();
        var draftId = group.EnvironmentVersionRef!.Id;

        // When
        var preview = DraftVersionPreviewWorkflow.For(Environment, [group], "sha256:before", createdById: null);

        // Then
        Assert.IsTrue(preview.IsCurrentFor(draftId, "sha256:before"));
        Assert.IsFalse(preview.IsCurrentFor(draftId, "sha256:after"));
        Assert.IsFalse(preview.IsCurrentFor(Guid.CreateVersion7(), "sha256:before"));
    }

    // Why: a group that depends on no other group is reached when it is made, and that event starts its plan half on the
    // worker. Without the event the plan would stay pending, because nothing else starts it.
    [TestMethod]
    public void APreviewsGroup_IsReachedWhenItIsMade_AndNamesItsWorkflowTypeAndInstance()
    {
        // Given / When
        var (plan, execution) = Planned();

        // Then
        Assert.IsTrue(execution.IsReached);
        Assert.AreEqual(WorkflowType.DraftVersionPreview, execution.WorkflowType);
        var reached = execution.DomainEvents!.OfType<GroupExecutionReachedDomainEvent>().Single();
        Assert.AreEqual(nameof(WorkflowType.DraftVersionPreview), reached.WorkflowType);
        Assert.AreEqual(plan.Id, reached.WorkflowId);
        Assert.AreEqual("slot-eu", reached.GroupKey);
        Assert.AreEqual(plan.InstanceStepGroups.Single().RequireInstance().Id, reached.InstanceId);
    }

    // Why: an apply's approvals are given on its plan, so its policy step asks plan time and before-deploy together, after
    // the plan. A checkpoint left out would let its rules through unasked, and a step that is no policy step asks nothing.
    [TestMethod]
    public void AnApplysPolicyStep_AsksOnPlanAndBeforeDeploy_AsAPreviewsDoes_AndNoOtherStepIsAPolicyStep()
    {
        // Given
        var apply = ProvisionWorkflow.For(Environment, [Group()], Requester);
        var (preview, _) = Planned();
        var (provision, _) = Published();

        // When / Then
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy],
            apply.PolicyCheckpointsOf("slot-eu", InstanceWorkflow.Keys.Policy));
        Assert.AreSequenceEqual(
            [PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy],
            preview.PolicyCheckpointsOf("slot-eu", InstanceWorkflow.Keys.Policy));
        Assert.IsEmpty(apply.PolicyCheckpointsOf("slot-eu", InstanceWorkflow.Keys.Plan));
        Assert.IsEmpty(provision.PolicyCheckpointsOf(InstanceWorkflow.Keys.Gate, InstanceWorkflow.Keys.Queue));
    }

    // ── The instance lease ──

    // Why: the lease keeps any other work in Lembos away from an instance from the plan to the end of the apply. A
    // group that gave its instance back while it waited for approval would let other work change what it is about to
    // apply to.
    [TestMethod]
    public void AnInstanceStepGroup_HoldsItsInstance_FromWhenItIsReached_ThroughTheWaitForApproval_UntilItEnds()
    {
        // Given
        var (_, group) = Applying();

        // When
        group.AskApprovals(InstanceWorkflow.Keys.Policy, OneApprover, null);

        // Then
        Assert.IsTrue(group.HoldsInstance);

        group.Reject(InstanceWorkflow.Keys.Policy, FourEyes.Id, Guid.CreateVersion7(), OwnerStanding.OwningGroup, Requester, "Not now.");
        Assert.IsFalse(group.HoldsInstance);
    }

    [TestMethod]
    public void AnInstanceStepGroupNotYetReached_HoldsNothing()
    {
        // Given / When
        var foundation = Level(InstanceType.Foundation);
        var apply = ProvisionWorkflow.For(Environment, [foundation, Level(InstanceType.Slot, after: [foundation.Key])], Requester);
        var group = new GroupExecution(apply, apply.LatestAttempt!, apply.FindGroup("slot-eu")!, Requester);

        // Then
        Assert.IsFalse(group.IsReached);
        Assert.IsFalse(group.HoldsInstance);
    }

    // ── Policy's approvals ──

    // Why: each policy is agreed to on its own. Pooled by scope, two policies asking for one person each would be met by
    // one approval, and one of them would pass with nobody agreeing to it.
    [TestMethod]
    public void WhatTheVerdictsAskFor_IsOneRequirementPerPolicyThatAsks_TheLargestCountOfEach_WithItsScope()
    {
        // Given: two policies of the default scope, one of them asking at several checkpoints; one that keeps to the
        // owning group; and one that asks for nobody
        var owners = new Asker(Guid.CreateVersion7(), "lembos/production-owners");
        var tagged = new Asker(Guid.CreateVersion7(), "lembos/tagged");
        PolicyEvaluation[] verdicts =
        [
            AsksFor(1, owners, ApproverScope.OwningGroup), AsksFor(1), AsksFor(1, OwnersAgree), AsksFor(2), AsksFor(0, tagged),
            AsksFor(1)
        ];

        // When
        var requirements = ApprovalRequirement.From(verdicts);

        // Then
        Assert.AreSequenceEqual(
            [
                new ApprovalRequirement(FourEyes.Id, FourEyes.Name, 2, ApproverScope.OwningGroupAndAbove),
                new ApprovalRequirement(OwnersAgree.Id, OwnersAgree.Name, 1, ApproverScope.OwningGroupAndAbove),
                new ApprovalRequirement(owners.Id, owners.Name, 1, ApproverScope.OwningGroup)
            ],
            requirements);
        Assert.AreSequenceEqual(requirements, Judged(verdicts).Asks);
        Assert.AreEqual(ApproverScope.OwningGroupAndAbove, AsksFor(1).ApproverScope);
        Assert.IsNull(AsksFor(0, scope: ApproverScope.OwningGroup).ApproverScope);
    }

    // Why: a policy whose rule held and that only asks for people is shown by its approvals. Listed again as a check, it
    // would read as a second rule that passed. A warning that also asks is a finding somebody has to read, so it stays.
    [TestMethod]
    public void ThePolicyStepsChecks_LeaveOutAPassThatOnlyAsksForPeople_AndKeepAWarningThatAlsoAsks()
    {
        // Given
        var warns = new PolicyEvaluation(
            OwnersAgree.Id, Guid.CreateVersion7(), OwnersAgree.Name, PolicyEvaluationPhase.OnPlan, PolicyEnforcement.Warn,
            "tags.owner is present", PolicyOutcome.Warn, "No owner tag.", requiredApprovals: 1);
        var passes = new PolicyEvaluation(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "lembos/tagged", PolicyEvaluationPhase.OnPlan,
            PolicyEnforcement.Enforce, "tags.team is present", PolicyOutcome.Pass, message: null);

        // When
        var report = Judged(AsksFor(1), warns, passes);

        // Then
        Assert.AreSequenceEqual([warns, passes], report.Checks);
        Assert.AreSequenceEqual([FourEyes.Id, OwnersAgree.Id], [.. report.Asks.Select(asked => asked.PolicyId)]);
    }

    // Why: every plan that changes something is asked for its approvals. Where its verdicts ask for nobody, the policy
    // step must end as a policy step with nobody to ask ends, or the apply after it would wait for nobody for ever.
    [TestMethod]
    public void AskingForApprovals_WhereTheVerdictsAskForNobody_EndsThePolicyStepAsCompletingItDoes()
    {
        // Given
        var (_, unjudged) = Applying();
        var (_, judged) = Applying();
        var verdicts = Judged(AsksFor(0));

        // When
        unjudged.AskApprovals(InstanceWorkflow.Keys.Policy, Judged(), null);
        judged.AskApprovals(InstanceWorkflow.Keys.Policy, verdicts, null);

        // Then
        var none = unjudged.FindStep(InstanceWorkflow.Keys.Policy)!;
        Assert.AreEqual(StepStatus.Inactive, none.Status);
        Assert.AreEqual(GroupExecution.NoPolicyApplies, none.Reason);
        Assert.AreEqual(Judged(), none.Report);

        var passed = judged.FindStep(InstanceWorkflow.Keys.Policy)!;
        Assert.AreEqual(StepStatus.Succeeded, passed.Status);
        Assert.AreEqual(verdicts, passed.Report);
        Assert.IsNull(((EvaluatePolicyReport)passed.Report!).Approvals);

        Assert.IsTrue(none.HasPassed && passed.HasPassed);
        Assert.IsEmpty(unjudged.DomainEvents!.OfType<ApprovalAskedDomainEvent>());
        Assert.IsEmpty(judged.DomainEvents!.OfType<ApprovalAskedDomainEvent>());
    }

    // Why: the people policy asks for agree to the plan its policy step judged, so the step waits where it judged, with
    // who it waits for beside the rules that asked. Asked again while it waits, it asks its people only once.
    [TestMethod]
    public void APolicyStepWhoseVerdictsAskForApprovals_WaitsInTheSameStep_SayingForWhom_AndIsAskedOnce()
    {
        // Given
        var (_, group) = Applying();
        var verdicts = OneApprover;

        // When
        group.AskApprovals(InstanceWorkflow.Keys.Policy, verdicts, null);
        group.AskApprovals(InstanceWorkflow.Keys.Policy, verdicts, null);

        // Then
        var policy = group.FindStep(InstanceWorkflow.Keys.Policy)!;
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        Assert.AreEqual("Waiting for 1 approver for lembos/four-eyes.", policy.Reason);

        var report = Assert.IsInstanceOfType<EvaluatePolicyReport>(policy.Report);
        Assert.AreSequenceEqual(verdicts.Verdicts, report.Verdicts);
        Assert.AreSequenceEqual(
            [new ApprovalRequirement(FourEyes.Id, FourEyes.Name, 1, ApproverScope.OwningGroupAndAbove)],
            report.Approvals!.Requirements);
        Assert.IsEmpty(report.Approvals.Approvals);

        var asked = group.DomainEvents!.OfType<ApprovalAskedDomainEvent>().Single();
        Assert.AreEqual(InstanceWorkflow.Keys.Policy, asked.StepKey);
        Assert.AreEqual(1, asked.ApprovalsAsked);
        Assert.AreEqual(StepStatus.Waiting, group.Status);
        Assert.AreEqual(StepStatus.Pending, group.FindStep(InstanceWorkflow.Keys.Apply)!.Status);
    }

    // Why: an approval only the person who asked could give waits for ever, and read only as waiting. Said on the step as
    // it starts to wait, the reader learns that somebody has to be given the permission first.
    [TestMethod]
    public void AnApprovalTooFewPeopleMayGive_SaysSo_OnTheStep()
    {
        // Given: the people holding the approve permission near the work, with where each stands toward its owner
        var (_, group) = Applying();
        var approvals = new PolicyApprovals(
            [new ApprovalRequirement(FourEyes.Id, FourEyes.Name, 2, ApproverScope.OwningGroupAndAbove)], []);
        var colleague = Guid.CreateVersion7();

        // When
        var nobody = approvals.ShortfallAmong([(Requester, OwnerStanding.OwningGroup)], Requester);
        var one = approvals.ShortfallAmong(
            [(Requester, OwnerStanding.OwningGroup), (colleague, OwnerStanding.OwningGroup), (Guid.CreateVersion7(), OwnerStanding.Outside)],
            Requester);
        var enough = approvals.ShortfallAmong(
            [(colleague, OwnerStanding.OwningGroup), (Guid.CreateVersion7(), OwnerStanding.GroupAbove)], Requester);
        group.AskApprovals(InstanceWorkflow.Keys.Policy, Judged(AsksFor(2)), null, nobody);

        // Then
        Assert.AreEqual(
            "Nobody is left who can approve this for lembos/four-eyes: it needs people in the group that owns this work or a "
            + $"group above it holding {Approve}, other than the person who asked. It waits until somebody there is given "
            + "that permission.",
            nobody);
        Assert.AreEqual(
            $"Only 1 more person in the group that owns this work or a group above it holding {Approve} can approve this for "
            + "lembos/four-eyes, and it needs 2.",
            one);
        Assert.IsNull(enough);
        Assert.AreEqual($"Waiting for 2 approvers for lembos/four-eyes. {nobody}", group.FindStep(InstanceWorkflow.Keys.Policy)!.Reason);
    }

    // Why: each policy is met by people of its own scope. Counted together, a person above the owning group would hide
    // that nobody may agree for a policy that keeps to the group, and the step would wait without saying why.
    [TestMethod]
    public void TooFewPeople_IsCountedPerPolicy_InThatPolicysScope()
    {
        // Given
        var approvals = new PolicyApprovals(
            [
                new ApprovalRequirement(FourEyes.Id, FourEyes.Name, 2, ApproverScope.OwningGroupAndAbove),
                new ApprovalRequirement(OwnersAgree.Id, OwnersAgree.Name, 1, ApproverScope.OwningGroup)
            ],
            []);
        var above = (Guid.CreateVersion7(), OwnerStanding.GroupAbove);
        var member = (Guid.CreateVersion7(), OwnerStanding.OwningGroup);

        // When
        var onlyAbove = approvals.ShortfallAmong([above], Requester);
        var withAMember = approvals.ShortfallAmong([above, member], Requester);

        // Then: the person above counts for the default scope, and not for the policy that keeps to the owning group
        Assert.AreEqual(
            $"Only 1 more person in the group that owns this work or a group above it holding {Approve} can approve this for "
            + "lembos/four-eyes, and it needs 2. Nobody is left who can approve this for lembos/owners-agree: it needs "
            + $"people in the group that owns this work holding {Approve}, other than the person who asked. It waits until "
            + "somebody there is given that permission.",
            onlyAbove);
        Assert.IsNull(withAMember);
    }

    // Why: a person who agreed for a policy cannot agree for it again. Counted as still able to, they would hide that the
    // policy needs somebody else.
    [TestMethod]
    public void TooFewPeople_LeavesOutWhoAlreadyAgreedForThatPolicy_AndNotForAnother()
    {
        // Given
        var member = Guid.CreateVersion7();
        var approvals = new PolicyApprovals(
            [
                new ApprovalRequirement(FourEyes.Id, FourEyes.Name, 2, ApproverScope.OwningGroupAndAbove),
                new ApprovalRequirement(OwnersAgree.Id, OwnersAgree.Name, 1, ApproverScope.OwningGroupAndAbove)
            ],
            [new StepApproval(FourEyes.Id, member, DateTimeOffset.UtcNow, null)]);

        // When
        var shortfall = approvals.ShortfallAmong([(member, OwnerStanding.OwningGroup)], Requester);

        // Then
        Assert.AreEqual(
            "Nobody is left who can approve this for lembos/four-eyes: it needs people in the group that owns this work or a "
            + $"group above it holding {Approve}, other than the person who asked. It waits until somebody there is given "
            + "that permission.",
            shortfall);
    }

    // Why: the approval asks for a second person. If the person who asked for the work could approve it, one person alone
    // could apply a change that policy says needs two. Saying no to their own work is a cancel, and the refusal says so.
    [TestMethod]
    public void ThePersonWhoAskedForTheWork_CannotApproveOrRejectIt()
    {
        // Given
        var (_, group) = Applying();
        group.AskApprovals(InstanceWorkflow.Keys.Policy, OneApprover, null);
        const OwnerStanding member = OwnerStanding.OwningGroup;

        // When / Then
        Assert.IsFalse(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, FourEyes.Id, Requester, member, Requester));
        Assert.IsFalse(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, Requester, member, Requester));
        Assert.IsFalse(group.CanBeRejectedBy(InstanceWorkflow.Keys.Policy, FourEyes.Id, Requester, member, Requester));
        Assert.AreEqual(
            "The person who asked for this work cannot approve it. They may cancel it instead.",
            group.ApprovalRefusalFor(InstanceWorkflow.Keys.Policy, FourEyes.Id, Requester, member, Requester));
        Assert.AreEqual(
            "The person who asked for this work cannot approve it. They may cancel it instead.",
            Refusal(() => group.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, Requester, null, member, Requester)));
        Assert.AreEqual(
            "The person who asked for this work cannot reject it. They may cancel it instead.",
            Refusal(() => group.Reject(InstanceWorkflow.Keys.Policy, FourEyes.Id, Requester, member, Requester, "Wrong version.")));
        Assert.AreEqual(StepStatus.Waiting, group.FindStep(InstanceWorkflow.Keys.Policy)!.Status);
    }

    // Why: a person decides every policy they may at once, so no single press decides anything. A no for any of them is
    // the decision: were the agreements sent with it recorded, the step would read as agreed to by somebody who refused it.
    [TestMethod]
    public void Deciding_ANoForAnyPolicy_RejectsTheStep_AndRecordsNoneOfTheAgreements()
    {
        // Given
        var (_, group) = Applying();
        group.AskApprovals(InstanceWorkflow.Keys.Policy, Judged(AsksFor(1), AsksFor(1, OwnersAgree)), null);
        var reviewer = Guid.CreateVersion7();

        // When
        group.Decide(
            InstanceWorkflow.Keys.Policy,
            [(FourEyes.Id, true), (OwnersAgree.Id, false)],
            reviewer,
            null,
            "Not this week.",
            OwnerStanding.OwningGroup,
            Requester);

        // Then
        var approvals = ((EvaluatePolicyReport)group.FindStep(InstanceWorkflow.Keys.Policy)!.Report!).Approvals!;
        Assert.AreEqual(StepStatus.Rejected, group.FindStep(InstanceWorkflow.Keys.Policy)!.Status);
        Assert.AreEqual((OwnersAgree.Id, "Not this week."), (approvals.RejectedFor, approvals.RejectedBecause));
        Assert.IsEmpty(approvals.Approvals);
    }

    // Why: agreeing for every policy at once records each, and the step passes as it would had each been agreed to in turn.
    [TestMethod]
    public void Deciding_AgreeingForEveryPolicy_RecordsEach_AndPassesTheStep()
    {
        // Given
        var (_, group) = Applying();
        group.AskApprovals(InstanceWorkflow.Keys.Policy, Judged(AsksFor(1), AsksFor(1, OwnersAgree)), null);
        var reviewer = Guid.CreateVersion7();

        // When
        group.Decide(
            InstanceWorkflow.Keys.Policy,
            [(FourEyes.Id, true), (OwnersAgree.Id, true)],
            reviewer,
            "Looks right.",
            null,
            OwnerStanding.OwningGroup,
            Requester);

        // Then
        var approvals = ((EvaluatePolicyReport)group.FindStep(InstanceWorkflow.Keys.Policy)!.Report!).Approvals!;
        Assert.AreEqual(StepStatus.Succeeded, group.FindStep(InstanceWorkflow.Keys.Policy)!.Status);
        Assert.AreSequenceEqual(
            [(FourEyes.Id, reviewer, "Looks right."), (OwnersAgree.Id, reviewer, "Looks right.")],
            [.. approvals.Approvals.Select(approval => (approval.PolicyId, approval.ApprovedById, approval.Comment))]);
    }

    // Why: a policy decided twice in one act could say yes and no at once, and which one counted would depend on order.
    [TestMethod]
    public void Deciding_APolicyTwice_IsRefused()
    {
        // Given
        var (_, group) = Applying();
        group.AskApprovals(InstanceWorkflow.Keys.Policy, OneApprover, null);

        // When / Then
        Assert.AreEqual(
            "Each policy is decided once.",
            Refusal(() => group.Decide(
                InstanceWorkflow.Keys.Policy,
                [(FourEyes.Id, true), (FourEyes.Id, false)],
                Guid.CreateVersion7(),
                null,
                "No.",
                OwnerStanding.OwningGroup,
                Requester)));
        Assert.AreEqual(StepStatus.Waiting, group.FindStep(InstanceWorkflow.Keys.Policy)!.Status);
    }

    // Why: each policy is agreed to on its own. A step that passed once one policy had its people would apply a change
    // the other policy has not agreed to. Until both are met it waits, and says for which.
    [TestMethod]
    public void AStepJudgedByTwoPolicies_WaitsForBoth_SayingForWhich_AndPassesOnlyWhenBothAreMet()
    {
        // Given
        var (_, group) = Applying();
        var policy = group.FindStep(InstanceWorkflow.Keys.Policy)!;
        var reviewer = Guid.CreateVersion7();
        var owner = Guid.CreateVersion7();

        // When: both policies ask for one person
        group.AskApprovals(InstanceWorkflow.Keys.Policy, Judged(AsksFor(1), AsksFor(1, OwnersAgree)), null);

        // Then
        Assert.AreEqual("Waiting for 1 approver for lembos/four-eyes and 1 approver for lembos/owners-agree.", policy.Reason);

        // When: one person agrees for the four-eyes policy
        group.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, reviewer, "Looks right.", OwnerStanding.GroupAbove, Requester);

        // Then: it still waits, now only for the other policy
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        Assert.AreEqual("Waiting for 1 approver for lembos/owners-agree.", policy.Reason);
        Assert.AreEqual(StepStatus.Pending, group.FindStep(InstanceWorkflow.Keys.Apply)!.Status);
        Assert.IsEmpty(group.DomainEvents!.OfType<StepApprovedDomainEvent>());
        Assert.IsFalse(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, FourEyes.Id, owner, OwnerStanding.OwningGroup, Requester));
        Assert.IsTrue(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, OwnersAgree.Id, owner, OwnerStanding.OwningGroup, Requester));

        // When: a second person agrees for the other
        group.Approve(InstanceWorkflow.Keys.Policy, OwnersAgree.Id, owner, null, OwnerStanding.OwningGroup, Requester);

        // Then
        Assert.AreEqual(StepStatus.Succeeded, policy.Status);
        var report = (EvaluatePolicyReport)policy.Report!;
        Assert.HasCount(2, report.Verdicts);
        Assert.IsTrue(report.Approvals!.IsMet);
        Assert.AreSequenceEqual(
            [(FourEyes.Id, reviewer, "Looks right."), (OwnersAgree.Id, owner, (string?)null)],
            [.. report.Approvals.Approvals.Select(approval => (approval.PolicyId, approval.ApprovedById, approval.Comment))]);
        Assert.HasCount(1, group.DomainEvents!.OfType<StepApprovedDomainEvent>());
        Assert.AreSequenceEqual(
            [FourEyes.Id, OwnersAgree.Id],
            [.. group.DomainEvents!.OfType<StepApprovalRecordedDomainEvent>().Select(recorded => recorded.PolicyId!.Value)]);

        group.StartStep(InstanceWorkflow.Keys.Apply, null);
        Assert.AreEqual(StepStatus.Running, group.FindStep(InstanceWorkflow.Keys.Apply)!.Status);
    }

    // Why: a person may agree for every policy that asks them, but counts once for each. Counted twice for one policy,
    // one person alone could meet a policy that asks for two.
    [TestMethod]
    public void OnePerson_MayAgreeForTwoPolicies_AndCountsOnceForEach()
    {
        // Given
        var (_, group) = Applying();
        group.AskApprovals(InstanceWorkflow.Keys.Policy, Judged(AsksFor(2), AsksFor(1, OwnersAgree)), null);
        var policy = group.FindStep(InstanceWorkflow.Keys.Policy)!;
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();

        // When: the first agrees for both, the second for the four-eyes policy
        group.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, first, null, OwnerStanding.OwningGroup, Requester);
        group.Approve(InstanceWorkflow.Keys.Policy, OwnersAgree.Id, first, null, OwnerStanding.OwningGroup, Requester);

        // Then: the four-eyes policy still owes one, which the first cannot give
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        Assert.AreEqual("Waiting for 1 approver for lembos/four-eyes.", policy.Reason);
        Assert.IsFalse(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, first, OwnerStanding.OwningGroup, Requester));
        Assert.IsTrue(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, second, OwnerStanding.OwningGroup, Requester));

        group.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, second, null, OwnerStanding.OwningGroup, Requester);

        Assert.AreEqual(StepStatus.Succeeded, policy.Status);
        Assert.AreSequenceEqual(
            [(FourEyes.Id, 2, 2), (OwnersAgree.Id, 1, 1)],
            [.. ((EvaluatePolicyReport)policy.Report!).Approvals!.Owed.Select(owed => (owed.PolicyId, owed.Required, owed.Collected))]);
        Assert.AreEqual(3, group.DomainEvents!.OfType<StepApprovedDomainEvent>().Single().Approvals);
        // Agreeing for one policy while the other would still take them keeps their request open; after both, it is not.
        Assert.AreSequenceEqual(
            [true, false, false],
            [.. group.DomainEvents!.OfType<StepApprovalRecordedDomainEvent>().Select(recorded => recorded.StillAsked)]);
    }

    // Why: the worker's policy activity can be delivered again while the step waits. Asked again, a step that started its
    // count over would silently drop the approvals already given, and the people who gave them would have to agree again.
    [TestMethod]
    public void APolicyStepAskedAgainWhileItWaits_KeepsWhoHasAgreed()
    {
        // Given
        var (_, group) = Applying();
        group.AskApprovals(InstanceWorkflow.Keys.Policy, Judged(AsksFor(2)), null);
        group.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, Guid.CreateVersion7(), null, OwnerStanding.OwningGroup, Requester);

        // When
        group.AskApprovals(InstanceWorkflow.Keys.Policy, Judged(AsksFor(2)), null);

        // Then
        var policy = group.FindStep(InstanceWorkflow.Keys.Policy)!;
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        Assert.HasCount(1, ((EvaluatePolicyReport)policy.Report!).Approvals!.Approvals);
        Assert.HasCount(1, group.DomainEvents!.OfType<ApprovalAskedDomainEvent>());
    }

    // Why: a policy's scope says whose members may agree for it. Without the refusal, somebody outside the work's groups
    // could approve it, or somebody above the owning group could approve for a policy that keeps to the group.
    [TestMethod]
    public void AnApprovalOrARejection_IsRefused_ForSomebodyOutsideThePolicysScope_NamingTheScope()
    {
        // Given
        var (_, group) = Applying();
        group.AskApprovals(
            InstanceWorkflow.Keys.Policy, Judged(AsksFor(1), AsksFor(1, OwnersAgree, ApproverScope.OwningGroup)), null);
        var person = Guid.CreateVersion7();

        // When / Then
        Assert.AreEqual(
            "Only members of the group that owns this work or a group above it may approve this for lembos/four-eyes.",
            Refusal(() => group.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, person, null, OwnerStanding.Outside, Requester)));
        Assert.AreEqual(
            "Only members of the group that owns this work may approve this for lembos/owners-agree.",
            Refusal(() => group.Approve(InstanceWorkflow.Keys.Policy, OwnersAgree.Id, person, null, OwnerStanding.GroupAbove, Requester)));
        Assert.AreEqual(
            "Only members of the group that owns this work may reject this for lembos/owners-agree.",
            Refusal(() => group.Reject(InstanceWorkflow.Keys.Policy, OwnersAgree.Id, person, OwnerStanding.GroupAbove, Requester, "No.")));
        Assert.IsFalse(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, OwnersAgree.Id, person, OwnerStanding.GroupAbove, Requester));
        Assert.IsFalse(group.CanBeRejectedBy(InstanceWorkflow.Keys.Policy, OwnersAgree.Id, person, OwnerStanding.GroupAbove, Requester));
        Assert.IsFalse(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, person, OwnerStanding.Outside, Requester));

        // Then: the person above the owning group still may for the policy whose scope reaches them
        Assert.IsTrue(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, person, OwnerStanding.GroupAbove, Requester));
        Assert.IsTrue(group.CanBeRejectedBy(InstanceWorkflow.Keys.Policy, FourEyes.Id, person, OwnerStanding.GroupAbove, Requester));
        Assert.IsEmpty(((EvaluatePolicyReport)group.FindStep(InstanceWorkflow.Keys.Policy)!.Report!).Approvals!.Approvals);
    }

    // Why: each refusal stops an agreement that nothing should count. Agreeing twice for one policy would let one person
    // meet a policy that asks for two; agreeing for a policy that asks nobody, or that has its people, would record an
    // agreement nothing asked for.
    [TestMethod]
    public void AnApproval_IsRefused_TwiceForOnePolicy_ForAPolicyThatAsksNobody_AndForAPolicyThatHasItsPeople()
    {
        // Given: the four-eyes policy asks for two, the owners policy for one, and a third policy judged without asking
        var (_, group) = Applying();
        var asksNobody = new Asker(Guid.CreateVersion7(), "lembos/tagged");
        group.AskApprovals(
            InstanceWorkflow.Keys.Policy, Judged(AsksFor(2), AsksFor(1, OwnersAgree), AsksFor(0, asksNobody)), null);
        var reviewer = Guid.CreateVersion7();
        group.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, reviewer, null, OwnerStanding.OwningGroup, Requester);
        group.Approve(InstanceWorkflow.Keys.Policy, OwnersAgree.Id, reviewer, null, OwnerStanding.OwningGroup, Requester);
        var colleague = Guid.CreateVersion7();

        // When / Then
        Assert.AreEqual(
            "You have already approved this for lembos/four-eyes.",
            Refusal(() => group.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, reviewer, null, OwnerStanding.OwningGroup, Requester)));
        Assert.AreEqual(
            "lembos/owners-agree has every approval it asks for.",
            Refusal(() => group.Approve(InstanceWorkflow.Keys.Policy, OwnersAgree.Id, colleague, null, OwnerStanding.OwningGroup, Requester)));
        Assert.AreEqual(
            "That policy does not ask anybody to agree to this work.",
            Refusal(() => group.Approve(InstanceWorkflow.Keys.Policy, asksNobody.Id, colleague, null, OwnerStanding.OwningGroup, Requester)));
        Assert.AreEqual(
            "That policy does not ask anybody to agree to this work.",
            Refusal(() => group.Reject(InstanceWorkflow.Keys.Policy, asksNobody.Id, colleague, OwnerStanding.OwningGroup, Requester, "No.")));
        Assert.IsFalse(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, asksNobody.Id, colleague, OwnerStanding.OwningGroup, Requester));

        var policy = group.FindStep(InstanceWorkflow.Keys.Policy)!;
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        Assert.HasCount(2, ((EvaluatePolicyReport)policy.Report!).Approvals!.Approvals);
    }

    // Why: approvals are kept on the policy step that asked for them. Approving any other step, or a policy step that
    // waits for nobody, would record an agreement that nothing asked for.
    [TestMethod]
    public void OnlyAPolicyStepThatWaitsForApprovals_IsApprovedOrRejected()
    {
        // Given
        var (_, group) = Applying();
        var reviewer = Guid.CreateVersion7();

        // When / Then
        Assert.Contains("not a policy step", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => group.AskApprovals(InstanceWorkflow.Keys.Plan, OneApprover, null)).Message);
        Assert.Contains("not a policy step", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => group.Approve(InstanceWorkflow.Keys.Apply, FourEyes.Id, reviewer, null, OwnerStanding.OwningGroup, Requester)).Message);
        Assert.Contains("not waiting for approval", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => group.Reject(InstanceWorkflow.Keys.Policy, FourEyes.Id, reviewer, OwnerStanding.OwningGroup, Requester, "No.")).Message);

        group.CompletePolicyStep(InstanceWorkflow.Keys.Policy, Judged(AsksFor(0)), null);

        Assert.IsFalse(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, reviewer, OwnerStanding.OwningGroup, Requester));
        Assert.IsFalse(group.CanBeApprovedBy(InstanceWorkflow.Keys.Policy, FourEyes.Id, reviewer, OwnerStanding.OwningGroup, Requester));
        Assert.IsFalse(group.CanBeRejectedBy(InstanceWorkflow.Keys.Policy, FourEyes.Id, reviewer, OwnerStanding.OwningGroup, Requester));
        Assert.Contains("not waiting for approval", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => group.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, reviewer, null, OwnerStanding.OwningGroup, Requester)).Message);
    }

    // Why: a rejection for any one policy rejects the work. A step that went on waiting for the other policies would let
    // their people approve a change somebody has already said no to.
    [TestMethod]
    public void ARejectionForOnePolicy_EndsThePolicyStepRejected_SayingWhyAndForWhich_CancelsTheStepsAfterIt_AndEndsTheGroupRejected()
    {
        // Given: the four-eyes policy already has its person
        var (_, group) = Applying();
        group.AskApprovals(InstanceWorkflow.Keys.Policy, Judged(AsksFor(1), AsksFor(1, OwnersAgree)), null);
        var colleague = Guid.CreateVersion7();
        group.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, colleague, null, OwnerStanding.OwningGroup, Requester);
        var reviewer = Guid.CreateVersion7();

        // When
        group.Reject(
            InstanceWorkflow.Keys.Policy, OwnersAgree.Id, reviewer, OwnerStanding.OwningGroup, Requester, " The plan destroys the database. ");

        // Then
        var policy = group.FindStep(InstanceWorkflow.Keys.Policy)!;
        Assert.AreEqual(StepStatus.Rejected, policy.Status);
        Assert.AreEqual("Rejected: The plan destroys the database.", policy.Reason);
        var report = (EvaluatePolicyReport)policy.Report!;
        Assert.HasCount(2, report.Verdicts);
        Assert.AreEqual(reviewer, report.Approvals!.RejectedById);
        Assert.AreEqual("The plan destroys the database.", report.Approvals.RejectedBecause);
        Assert.AreEqual(OwnersAgree.Id, report.Approvals.RejectedFor);
        Assert.AreEqual(colleague, report.Approvals.Approvals.Single().ApprovedById);
        var rejected = group.DomainEvents!.OfType<StepRejectedDomainEvent>().Single();
        Assert.AreEqual("The plan destroys the database.", rejected.Reason);
        Assert.AreEqual(OwnersAgree.Id, rejected.PolicyId);
        Assert.IsEmpty(group.DomainEvents!.OfType<StepApprovedDomainEvent>());

        var apply = group.FindStep(InstanceWorkflow.Keys.Apply)!;
        Assert.AreEqual(StepStatus.Cancelled, apply.Status);
        Assert.AreEqual("Not reached: the plan was rejected.", apply.Reason);
        Assert.AreEqual(StepStatus.Cancelled, group.FindStep(InstanceWorkflow.Keys.Outputs)!.Status);
        Assert.IsTrue(group.IsEnded);
        Assert.AreEqual(StepStatus.Rejected, group.Status);
        Assert.IsFalse(group.HasPassed);
    }

    // ── A policy that stops gating work while work waits for it ──

    // Why: a suspended policy is not evaluated for new work, but work already waiting for its approvals waited for ever
    // for people that nothing asked for any more.
    [TestMethod]
    public void APolicyThatStopsGating_ReleasesTheStepWaitingOnlyForIt_WhichPassesAsWithItsLastApproval()
    {
        // Given
        var (_, group) = Applying();
        group.AskApprovals(InstanceWorkflow.Keys.Policy, OneApprover, null);
        var operatorId = Guid.CreateVersion7();

        // When
        var released = group.ReleaseApprovalsOf(FourEyes.Id, "was suspended: under review", operatorId);

        // Then
        Assert.IsTrue(released);
        var policy = group.FindStep(InstanceWorkflow.Keys.Policy)!;
        Assert.AreEqual(StepStatus.Succeeded, policy.Status);
        var approvals = ((EvaluatePolicyReport)policy.Report!).Approvals!;
        Assert.AreSequenceEqual(
            [new ReleasedPolicy(FourEyes.Id, FourEyes.Name, "was suspended: under review")],
            approvals.Released!);
        Assert.IsEmpty(approvals.Owed);
        Assert.HasCount(1, approvals.Requirements);

        var approved = group.DomainEvents!.OfType<StepApprovedDomainEvent>().Single();
        Assert.AreEqual("lembos/four-eyes was suspended: under review", approved.ReleasedBecause);
        Assert.AreEqual(0, approved.Approvals);
        Assert.AreEqual(nameof(StepStatus.Succeeded), group.DomainEvents!.OfType<StepExecutionChangedDomainEvent>().Last().Status);
    }

    // Why: another policy that still asks keeps the step waiting, and the agreements given for the released policy stay
    // recorded rather than being discarded.
    [TestMethod]
    public void APolicyThatStopsGating_LeavesTheStepWaitingForTheOthers_AndKeepsWhoAgreed()
    {
        // Given
        var (_, group) = Applying();
        group.AskApprovals(InstanceWorkflow.Keys.Policy, Judged(AsksFor(2), AsksFor(1, OwnersAgree)), null);
        var colleague = Guid.CreateVersion7();
        group.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, colleague, null, OwnerStanding.OwningGroup, Requester);

        // When
        group.ReleaseApprovalsOf(FourEyes.Id, "was archived: replaced", null);

        // Then
        var policy = group.FindStep(InstanceWorkflow.Keys.Policy)!;
        Assert.AreEqual(StepStatus.Waiting, policy.Status);
        Assert.AreEqual("Waiting for 1 approver for lembos/owners-agree.", policy.Reason);
        var approvals = ((EvaluatePolicyReport)policy.Report!).Approvals!;
        Assert.AreEqual(colleague, approvals.Approvals.Single().ApprovedById);
        Assert.AreSequenceEqual([OwnersAgree.Id], [.. approvals.Owed.Select(owed => owed.PolicyId)]);
        Assert.IsEmpty(group.DomainEvents!.OfType<StepApprovedDomainEvent>());
        Assert.AreEqual(
            "lembos/four-eyes no longer asks anybody to agree to this work: it was archived: replaced",
            Refusal(() => group.Approve(
                InstanceWorkflow.Keys.Policy, FourEyes.Id, Guid.CreateVersion7(), null, OwnerStanding.OwningGroup, Requester)));
    }

    // Why: whoever suspends a policy is told what that releases. Work that another policy still holds must not be said
    // to go on.
    [TestMethod]
    public void WhatAWaitingStepStillOwes_BesideOnePolicy_NamesTheOthers()
    {
        // Given
        var (_, alone) = Applying();
        alone.AskApprovals(InstanceWorkflow.Keys.Policy, OneApprover, null);
        var (_, shared) = Applying();
        shared.AskApprovals(InstanceWorkflow.Keys.Policy, Judged(AsksFor(1), AsksFor(1, OwnersAgree)), null);

        // When / Then
        Assert.IsEmpty(alone.StillOwedBeside(FourEyes.Id)!);
        Assert.AreSequenceEqual([OwnersAgree.Name], [.. shared.StillOwedBeside(FourEyes.Id)!]);
        Assert.IsNull(alone.StillOwedBeside(OwnersAgree.Id));
    }

    [TestMethod]
    public void APolicyThatNeverAskedHere_OrAStepNoLongerWaiting_IsLeftAlone()
    {
        // Given
        var (_, waiting) = Applying();
        waiting.AskApprovals(InstanceWorkflow.Keys.Policy, OneApprover, null);
        var (_, approved) = Applying();
        approved.AskApprovals(InstanceWorkflow.Keys.Policy, OneApprover, null);
        approved.Approve(InstanceWorkflow.Keys.Policy, FourEyes.Id, Guid.CreateVersion7(), null, OwnerStanding.OwningGroup, Requester);

        // When
        var other = waiting.ReleaseApprovalsOf(OwnersAgree.Id, "was suspended: no reason", null);
        var ended = approved.ReleaseApprovalsOf(FourEyes.Id, "was suspended: no reason", null);

        // Then
        Assert.IsFalse(other);
        Assert.IsFalse(ended);
        Assert.AreEqual(StepStatus.Waiting, waiting.FindStep(InstanceWorkflow.Keys.Policy)!.Status);
        Assert.IsNull(((EvaluatePolicyReport)approved.FindStep(InstanceWorkflow.Keys.Policy)!.Report!).Approvals!.Released);
    }

    // ── Cancel ──

    [TestMethod]
    public void ACancel_WhileTheApprovalWaits_EndsTheGroupAtOnce()
    {
        // Given
        var (_, group) = Applying();
        group.AskApprovals(InstanceWorkflow.Keys.Policy, OneApprover, null);

        // When
        group.RequestCancel("Wrong version.", Requester);

        // Then
        Assert.IsTrue(group.IsEnded);
        Assert.AreEqual(StepStatus.Cancelled, group.Status);
        Assert.AreEqual("Wrong version.", group.CancellationReason);
        Assert.IsNull(group.CancelRequestedAt);
        Assert.IsTrue(group.DomainEvents!.OfType<GroupExecutionCancellationRequestedDomainEvent>().Single().AtRest);
    }

    // Why: while a step runs, the record cannot tell how far the tool got. Ending the group at once would read as nothing
    // happening while the tool was still changing the group; the worker stops the tool and ends the step instead.
    [TestMethod]
    public void ACancel_WhileAStepRuns_AsksTheWorkerToStop_AndEndsNothingYet()
    {
        // Given
        var (_, group) = Applying();
        group.CompletePolicyStep(InstanceWorkflow.Keys.Policy, Judged(), null);
        group.StartStep(InstanceWorkflow.Keys.Apply, null);

        // When
        group.RequestCancel("Wrong version.", Requester);
        group.RequestCancel("Asked twice.", Requester);

        // Then
        Assert.IsFalse(group.IsEnded);
        Assert.IsNotNull(group.CancelRequestedAt);
        Assert.AreEqual("Wrong version.", group.CancellationReason);
        Assert.IsFalse(group.DomainEvents!.OfType<GroupExecutionCancellationRequestedDomainEvent>().Single().AtRest);
    }

    [TestMethod]
    public void ACancel_OfAGroupThatEnded_IsRefused()
    {
        // Given
        var (_, group) = Applying();
        group.AskApprovals(InstanceWorkflow.Keys.Policy, OneApprover, null);
        group.Reject(InstanceWorkflow.Keys.Policy, FourEyes.Id, Guid.CreateVersion7(), OwnerStanding.OwningGroup, Requester, "No.");

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => group.RequestCancel("Too late.", Requester));
    }

    // Why: people are told when a group group fails, and they are told from the trail. Without an audited event of its
    // own a failure would end the group silently.
    [TestMethod]
    public void AnInstanceStepGroupThatFails_SaysAtWhichStepAndWhy()
    {
        // Given
        var (_, execution) = Planned();

        // When: the step fails, and the worker ends the steps it did not reach
        execution.FailStep(InstanceWorkflow.Keys.Resolve, "No target answers aws.", null);
        Assert.IsEmpty(execution.DomainEvents!.OfType<GroupExecutionFailedDomainEvent>());
        execution.Cancel("Not reached: resolve failed.", null);

        // Then
        var failed = execution.DomainEvents!.OfType<GroupExecutionFailedDomainEvent>().Single();
        Assert.AreEqual(InstanceWorkflow.Keys.Resolve, failed.StepKey);
        Assert.AreEqual("No target answers aws.", failed.Error);
    }

    // Why: a policy step that blocks an apply fails the group. Without its verdicts on the failed step, a reader would
    // see the failure and not which policy said no.
    [TestMethod]
    public void AFailedPolicyStep_KeepsTheVerdictsThatBlockedIt()
    {
        // Given
        var (_, group) = Applying();
        var report = Judged(new PolicyEvaluation(
            Guid.CreateVersion7(), Guid.CreateVersion7(), "Tagged", PolicyEvaluationPhase.OnPlan, PolicyEnforcement.Enforce,
            "tags.owner is present", PolicyOutcome.Fail, "No owner tag."));

        // When
        group.FailStep(InstanceWorkflow.Keys.Policy, "Blocked by policy.", null, report);

        // Then
        Assert.IsTrue(report.Blocks);
        Assert.AreEqual(report, group.FindStep(InstanceWorkflow.Keys.Policy)!.Report);
        Assert.AreEqual(StepStatus.Failed, group.Status);
    }

    // ── The group ──

    // Why: a foundation is under every slot and uses one slot's targets and values. A foundation's group without a slot
    // would have no targets or values to work with.
    [TestMethod]
    public void AFoundationsGroup_KeepsTheSlotWhoseTargetsItUses()
    {
        // Given / When
        var (plan, _) = Planned(Preview(InstanceType.Foundation));

        // Then
        Assert.AreEqual("eu", plan.InstanceStepGroups.Single().SlotName);
        Assert.AreEqual("foundation", plan.InstanceStepGroups.Single().Key);
        Assert.AreEqual("Preview the foundation", plan.InstanceStepGroups.Single().Label);
    }

    // Why: a slot's level reads the foundation's outputs — the cluster it puts a namespace on. Reached beside the
    // foundation, it would plan against outputs that do not exist yet.
    [TestMethod]
    public void ASlotsLevel_IsReachedOnlyOnceTheFoundationItFollows_HasPassed()
    {
        // Given
        var foundation = Group(InstanceType.Foundation);
        var slot = new ProvisionStepGroup(
            InstanceType.Slot, EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7()), Environment,
            "eu", BlueprintToolType.Terraform, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()), specVersionRef: null, after: [foundation.Key]);

        var apply = ProvisionWorkflow.For(Environment, [foundation, slot], Requester);
        var executions = apply.Groups
            .Select(group => new GroupExecution(apply, apply.LatestAttempt!, group, Requester))
            .ToList();

        // When
        WorkflowGraph.Advance(apply, executions, null);

        // Then
        Assert.AreSequenceEqual([foundation.Key], slot.DependsOn);
        Assert.IsTrue(executions.Single(execution => execution.GroupKey == "foundation").HoldsInstance);
        Assert.IsFalse(executions.Single(execution => execution.GroupKey == slot.Key).HoldsInstance);
    }

    [TestMethod]
    public void AStepGroup_IsRefused_OutsideAnEnvironment_OrWithoutASlot_AndAPreview_OfAWorkload()
    {
        Assert.ThrowsExactly<OrchestratorDomainException>(() => new ProvisionStepGroup(
            InstanceType.Resource, EntityRef.To(DeliveryEntityTypes.WorkloadInstance, Guid.CreateVersion7()),
            EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()), "eu", BlueprintToolType.Terraform,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), null, null));

        Assert.ThrowsExactly<OrchestratorDomainException>(() => new ProvisionStepGroup(
            InstanceType.Slot, EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7()), Environment, " ",
            BlueprintToolType.Terraform, EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()), null,
            null));

        Assert.Contains("an environment's levels", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => Preview(InstanceType.Resource)).Message);
    }

    // ── Its steps ──

    // Why: a seal is recorded when a step ends, and Temporal may deliver the same end again (ADR007). If the same seal
    // changed the group's concurrency token, a person's action made in between would be refused for no reason.
    [TestMethod]
    public void TheSameSeal_RecordedAgain_ChangesNothing()
    {
        // Given
        var (_, execution) = Planned();
        var seal = new TranscriptSeal("transcripts/abc", 120, 4, "sha256:abc");
        execution.SealStepTranscript(InstanceWorkflow.Keys.Init, seal, null);
        var token = execution.ConcurrencyToken;

        // When
        execution.SealStepTranscript(InstanceWorkflow.Keys.Init, seal, null);

        // Then
        Assert.AreEqual(seal, execution.FindStep(InstanceWorkflow.Keys.Init)!.Transcript);
        Assert.AreEqual(token, execution.ConcurrencyToken);
    }

    [TestMethod]
    public void OnlyAStepTypeWithNothingToReport_HasAnEmptyReport()
    {
        Assert.IsInstanceOfType<InitReport>(StepReport.EmptyFor(WorkflowStepType.Init));
        Assert.IsInstanceOfType<RenderReport>(StepReport.EmptyFor(WorkflowStepType.Render));
        Assert.IsInstanceOfType<ApplyReport>(StepReport.EmptyFor(WorkflowStepType.Apply));
        Assert.IsInstanceOfType<UpgradeReport>(StepReport.EmptyFor(WorkflowStepType.Upgrade));
        Assert.IsNull(StepReport.EmptyFor(WorkflowStepType.Plan));
        Assert.IsNull(StepReport.EmptyFor(WorkflowStepType.EvaluatePolicy));
        Assert.IsNull(StepReport.EmptyFor(WorkflowStepType.ResolveConfiguration));
    }

    [TestMethod]
    public void APlanAndADiff_ReportTheFingerprintTheApplyMustMatch()
    {
        Assert.AreEqual("sha:plan", new PlanReport(true, 1, 0, 0, "sha:plan").PlannedChanges);
        Assert.AreEqual("sha:diff", new DiffReport(true, 2, "sha:diff").PlannedChanges);
        Assert.IsNull(new InitReport().PlannedChanges);
    }

    // Why: a group may open sessions only on the targets its first step chose. A provider's target is one of them, just
    // like the target the state is stored under.
    [TestMethod]
    public void AConfiguration_UsesItsTarget_AndEveryProvidersTarget_AndNothingElse()
    {
        // Given
        var dns = EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7());
        var resolved = new ResolveConfigurationReport(
            Target, new TerraformContext(new PlatformState(), "env/eu/slot", [new ProviderTarget("aws", "dns", dns, null)]));

        // Then
        Assert.IsTrue(resolved.UsesTarget(Target));
        Assert.IsTrue(resolved.UsesTarget(dns));
        Assert.IsFalse(resolved.UsesTarget(EntityRef.To(InfrastructureEntityTypes.ExecutionTarget, Guid.CreateVersion7())));
    }

    [TestMethod]
    public void ThePlanStep_WaitsForTheWorkspace_WhichWaitsForTheConfiguration()
    {
        // Given
        var (_, execution) = Planned();

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(
            () => execution.CompleteStep(InstanceWorkflow.Keys.Plan, new PlanReport(false, 0, 0, 0), null));

        execution.CompleteStep(InstanceWorkflow.Keys.Resolve,
            new ResolveConfigurationReport(Target, new TerraformContext(new PlatformState(), "env/eu/slot", [])), null);
        execution.CompleteStep(InstanceWorkflow.Keys.Init, new InitReport(), null);
        execution.CompleteStep(InstanceWorkflow.Keys.Plan, new PlanReport(true, 1, 0, 0), null);

        Assert.AreEqual(StepStatus.Succeeded, execution.FindStep(InstanceWorkflow.Keys.Plan)!.Status);
        Assert.IsFalse(execution.IsEnded);
    }

    // ── A published version's provision ──

    private static readonly EntityRef Version = EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7());

    private static ProvisionStepGroup Level(
        InstanceType level, string slot = "eu", IReadOnlyList<string>? after = null, EntityRef? version = null) =>
        new(level,
            EntityRef.To(DeliveryEntityTypes.EnvironmentInstance, Guid.CreateVersion7()),
            Environment,
            slot,
            BlueprintToolType.Terraform,
            EntityRef.To(InfrastructureEntityTypes.BlueprintVersion, Guid.CreateVersion7()),
            version ?? Version,
            specVersionRef: null,
            after: after);

    /// <summary>A version's provision of the foundation and one slot, each group made as the provision is.</summary>
    private static (ProvisionWorkflow Provision, List<GroupExecution> Executions) Published()
    {
        var foundation = Level(InstanceType.Foundation);
        var provision = ProvisionWorkflow.ForVersion(
            Environment, [foundation, Level(InstanceType.Slot, after: [foundation.Key])], Requester);

        return (provision,
            [.. provision.Groups.Select(group => new GroupExecution(provision, provision.LatestAttempt!, group, Requester))]);
    }

    private static GroupExecution Find(IEnumerable<GroupExecution> executions, string key) =>
        executions.Single(execution => execution.GroupKey == key);

    // Why: versions published in quick succession built at once contended for one state, and the older one could land
    // last. A version's provision waits for its turn, in a gate every level follows, before it touches a level.
    [TestMethod]
    public void AVersionsProvision_WaitsForItsTurn_InAGateOfOneStep_ThatEveryLevelFollows()
    {
        // Given
        var (provision, executions) = Published();
        var gate = Find(executions, InstanceWorkflow.Keys.Gate);

        // When / Then
        Assert.IsTrue(provision.IsQueued);
        Assert.AreEqual(Version, provision.BuildsVersion);
        var laidOut = Assert.IsInstanceOfType<GateStepGroup>(provision.FindGroup(InstanceWorkflow.Keys.Gate));
        Assert.AreEqual("Wait for its turn", laidOut.Label);
        Assert.AreSequenceEqual([InstanceWorkflow.Keys.Queue], [.. laidOut.Steps.Select(step => step.Key)]);
        Assert.AreEqual(WorkflowStepType.AwaitQueue, gate.FindStep(InstanceWorkflow.Keys.Queue)!.Type);
        Assert.AreSequenceEqual([InstanceWorkflow.Keys.Gate], provision.FindGroup("foundation")!.DependsOn);
        Assert.AreSequenceEqual([InstanceWorkflow.Keys.Gate, "foundation"], provision.FindGroup("slot-eu")!.DependsOn);
        Assert.IsTrue(gate.IsReached);
        Assert.IsFalse(executions.Any(execution => execution.HoldsInstance));
        Assert.Contains("has not been reached", Assert.ThrowsExactly<OrchestratorDomainException>(
            () => Find(executions, "foundation").StartStep(InstanceWorkflow.Keys.Resolve, null)).Message);
    }

    // Why: the queue step is what a person reads while a provision does nothing; without what it waits for, it reads as
    // stuck.
    [TestMethod]
    public void AQueueStep_Waits_SayingWhatItWaitsFor()
    {
        // Given
        var (_, executions) = Published();
        var gate = Find(executions, InstanceWorkflow.Keys.Gate);

        // When
        gate.WaitStep(InstanceWorkflow.Keys.Queue, "Waits for the provision made before it.", null, new AwaitQueueReport(1, 0));

        // Then
        var queue = gate.FindStep(InstanceWorkflow.Keys.Queue)!;
        Assert.AreEqual(StepStatus.Waiting, queue.Status);
        Assert.AreEqual("Waits for the provision made before it.", queue.Reason);
        Assert.AreEqual(new AwaitQueueReport(1, 0), queue.Report);
        Assert.AreEqual(StepStatus.Waiting, gate.Status);
    }

    // Why: work a person asks for is refused while its instances are busy, so it never waits; a queued gate there would
    // never be passed, since only a version's provision is looked at when its turn comes. With nothing to wait for, it
    // has no gate at all.
    [TestMethod]
    public void AnApplyAPersonAsksFor_IsNotQueued_HasNoGate_AndBuildsNoVersion()
    {
        // Given
        var apply = ProvisionWorkflow.For(Environment, [Level(InstanceType.Foundation)], Requester);

        // When / Then
        Assert.IsFalse(apply.IsQueued);
        Assert.IsNull(apply.BuildsVersion);
        Assert.IsNull(apply.FindGroup(InstanceWorkflow.Keys.Gate));
    }

    // Why: a version's provision builds one version of one environment's levels; a resource in it, or a second
    // version, would build something publishing never asked for.
    [TestMethod]
    public void AVersionsProvision_IsRefused_ForAnythingButOneVersionOfTheEnvironmentsLevels()
    {
        Assert.ThrowsExactly<OrchestratorDomainException>(() =>
            ProvisionWorkflow.ForVersion(Environment, [Level(InstanceType.Resource)], Requester));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ProvisionWorkflow.ForVersion(
            Environment,
            [Level(InstanceType.Foundation), Level(InstanceType.Slot, version: EntityRef.To(DeliveryEntityTypes.EnvironmentVersion, Guid.CreateVersion7()))],
            Requester));
        Assert.ThrowsExactly<OrchestratorDomainException>(() => ProvisionWorkflow.ForVersion(
            EntityRef.To(CatalogEntityTypes.Resource, Guid.CreateVersion7()), [Level(InstanceType.Foundation)], Requester));
    }

    // Why: a foundation that already stands as the version asks is not built again; marked inactive before it is
    // reached, it must still let the slots on it go, and must hold nothing while it does.
    [TestMethod]
    public void ALevelMarkedInactive_BeforeItIsReached_HoldsNothing_AndLetsTheLevelsAfterItGo()
    {
        // Given
        var (provision, executions) = Published();
        var gate = Find(executions, InstanceWorkflow.Keys.Gate);
        var foundation = Find(executions, "foundation");

        // When
        foundation.MarkInactive("Unchanged: the foundation already stands as version 2.0.0 asks.", null);
        gate.CompleteStep(InstanceWorkflow.Keys.Queue, new AwaitQueueReport(0, 0), null);
        WorkflowGraph.Advance(provision, executions, null);

        // Then
        Assert.AreEqual(StepStatus.Inactive, foundation.Status);
        Assert.IsTrue(foundation.HasPassed);
        Assert.IsFalse(foundation.IsReached);
        Assert.IsFalse(foundation.HoldsInstance);
        Assert.IsTrue(Find(executions, "slot-eu").IsReached);
        Assert.IsTrue(Find(executions, "slot-eu").HoldsInstance);
    }

    // Why: what starts a level's apply half is its policy step passing. A level marked inactive whole has its policy step
    // marked inactive too; read without whether the level was reached, that would start the apply of a plan never made.
    [TestMethod]
    public void TheStepsOfALevelMarkedInactive_SayItWasNotReached_AndAReachedLevelsStepsSayItWas()
    {
        // Given
        var (provision, executions) = Published();
        var gate = Find(executions, InstanceWorkflow.Keys.Gate);
        var foundation = Find(executions, "foundation");
        var slot = Find(executions, "slot-eu");

        // When
        foundation.MarkInactive("Unchanged: the foundation already stands as version 2.0.0 asks.", null);
        gate.CompleteStep(InstanceWorkflow.Keys.Queue, new AwaitQueueReport(0, 0), null);
        WorkflowGraph.Advance(provision, executions, null);
        slot.StartStep(InstanceWorkflow.Keys.Resolve, null);

        // Then
        var passedOver = foundation.DomainEvents!.OfType<StepExecutionChangedDomainEvent>().ToList();
        Assert.HasCount(foundation.Steps.Count, passedOver);
        Assert.IsTrue(passedOver.All(changed => !changed.Reached));
        Assert.IsTrue(passedOver.Any(changed => changed is
        {
            StepType: nameof(WorkflowStepType.EvaluatePolicy),
            Status: nameof(StepStatus.Inactive),
            GroupType: nameof(StepGroupType.Provision)
        }));
        Assert.IsTrue(gate.DomainEvents!.OfType<StepExecutionChangedDomainEvent>().Single().Reached);
        Assert.IsTrue(slot.DomainEvents!.OfType<StepExecutionChangedDomainEvent>().Single().Reached);
    }

    // Why: a level already reached holds its instance and may be planning; passing it over then would let the levels
    // after it start beside it.
    [TestMethod]
    public void ALevelAlreadyReached_IsNotMarkedInactive()
    {
        // Given
        var (_, execution) = Planned();

        // When / Then
        Assert.ThrowsExactly<OrchestratorDomainException>(() => execution.MarkInactive("Unchanged.", null));
    }
}
