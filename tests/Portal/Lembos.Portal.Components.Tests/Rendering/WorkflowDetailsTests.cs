using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// One workflow's details: its graph, the group it points at with its steps in order, and what each step reported. What
/// the workflow is and how it stands is the server's; the details only draw it.
/// </summary>
[TestClass]
public sealed class WorkflowDetailsTests : PortalTestContext
{
    private static readonly Guid WorkflowId = Guid.CreateVersion7();
    private static readonly Guid ExecutionId = Guid.CreateVersion7();
    private static readonly Guid PolicyId = Guid.CreateVersion7();

    /// <summary>
    /// A slot's update whose policy step waits for an approval, its plan naming what it changes; or,
    /// <paramref name="applyFailed"/>, its apply stopped part of the way; or, <paramref name="applyRetryAt"/>, its apply's
    /// worker went away and the next try is due then.
    /// </summary>
    private void AnUpdateWaitingForApproval(
        bool canApprove = true, bool applyFailed = false, DateTimeOffset? applyRetryAt = null)
    {
        var workflow = Stub.For<IGetWorkflowDetailsResult>(nameof(IGetWorkflowDetailsResult.Workflow), new
        {
            Id = WorkflowId,
            Type = WorkflowType.Provision,
            Title = "Apply v8",
            Status = (AttemptStatus?)AttemptStatus.Running,
            Attempt = 1,
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
            WaitingOn = Stub.For<IWorkflowDetailFields>(nameof(IWorkflowDetailFields.WaitingOn), new
            {
                GroupKey = "slot-eu",
                StepKey = "policy",
                Type = WorkflowStepType.EvaluatePolicy,
                Reason = "Waiting for 1 approver."
            }),
            Graph = Stub.For<IWorkflowDetailFields>(nameof(IWorkflowDetailFields.Graph), new
            {
                Nodes = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Nodes),
                    new { Key = "start", Label = "Start" },
                    new { Key = "gate", Label = "Gate", GroupKey = "gate" },
                    new { Key = "slot-eu", Label = "eu", GroupKey = "slot-eu", BoxKey = "prod" }),
                Edges = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Edges),
                    new { From = "start", To = "gate" },
                    new { From = "gate", To = "slot-eu" }),
                Boxes = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Boxes),
                    new { Key = "prod", Title = "northwind/prod" })
            }),
            Groups = Stub.ListFor<IWorkflowDetailFields>(nameof(IWorkflowDetailFields.Groups),
                new { Key = "gate", Label = "Wait for its turn", Type = StepGroupType.Gate },
                new
                {
                    Key = "slot-eu",
                    Label = "Apply slot eu",
                    Type = StepGroupType.Provision,
                    DependsOn = new[] { "gate" },
                    Steps = Stub.ListFor<IWorkflowGroupFields>(nameof(IWorkflowGroupFields.Steps),
                        new { Key = "plan", Label = "Plan", Type = WorkflowStepType.Plan },
                        new { Key = "policy", Label = "Policy", Type = WorkflowStepType.EvaluatePolicy },
                        new { Key = "apply", Label = "Apply", Type = WorkflowStepType.Apply })
                }),
            Executions = Stub.ListFor<IWorkflowDetailFields>(nameof(IWorkflowDetailFields.Executions),
                new { Id = Guid.CreateVersion7(), GroupKey = "gate", Status = StepStatus.Succeeded },
                new
                {
                    Id = ExecutionId,
                    GroupKey = "slot-eu",
                    Status = StepStatus.Waiting,
                    CanBeCancelled = true,
                    Steps = Stub.ListFor<IWorkflowExecutionFields>(nameof(IWorkflowExecutionFields.Steps),
                        new
                        {
                            Id = Guid.CreateVersion7(),
                            StepKey = "plan",
                            Type = WorkflowStepType.Plan,
                            Status = StepStatus.Succeeded,
                            Report = Stub.ForShape<IWorkflowStepFields, IPlanChangesFields>(nameof(IWorkflowStepFields.Report), new
                            {
                                Type = WorkflowStepType.Plan,
                                HasChanges = true,
                                Add = (int?)0,
                                Change = (int?)1,
                                Destroy = (int?)0,
                                Omitted = 3,
                                Changes = Stub.ListFor<IPlanChangesFields>(nameof(IPlanChangesFields.Changes),
                                    new { Address = "aws_db_instance.this", Action = ChangeAction.Update })
                            })
                        },
                        new
                        {
                            Id = Guid.CreateVersion7(),
                            StepKey = "policy",
                            Type = WorkflowStepType.EvaluatePolicy,
                            Status = StepStatus.Waiting,
                            Reason = "Waiting for 1 approver.",
                            CanApprove = canApprove,
                            CanReject = canApprove,
                            Report = Stub.ForShape<IWorkflowStepFields, IPolicyReportFields>(nameof(IWorkflowStepFields.Report), new
                            {
                                Type = WorkflowStepType.EvaluatePolicy,
                                Checkpoints = (IReadOnlyList<PolicyEvaluationPhase>)[PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy],
                                Blocks = false,
                                Verdicts = Stub.ListFor<IPolicyReportFields>(nameof(IPolicyReportFields.Verdicts),
                                    new { PolicyId, PolicyName = "Production changes", RuleSummary = "asks for an approval", RequiresApproval = true, RequiredApprovals = 1 }),
                                Checks = Stub.ListFor<IPolicyReportFields>(nameof(IPolicyReportFields.Checks)),
                                Approvals = Stub.For<IPolicyReportFields>(nameof(IPolicyReportFields.Approvals), new
                                {
                                    Owed = Stub.ListFor<IPolicyApprovalsFields>(nameof(IPolicyApprovalsFields.Owed),
                                        new
                                        {
                                            PolicyId,
                                            PolicyName = "Production changes",
                                            Scope = ApproverScope.OwningGroupAndAbove,
                                            Required = 1,
                                            Collected = 0,
                                            Outstanding = 1,
                                            CanApprove = canApprove,
                                            CanReject = canApprove
                                        })
                                })
                            })
                        },
                        applyFailed
                            ? new
                            {
                                Id = Guid.CreateVersion7(),
                                StepKey = "apply",
                                Type = WorkflowStepType.Apply,
                                Status = StepStatus.Failed,
                                Error = "terraform apply failed.",
                                Report = Stub.ForShape<IWorkflowStepFields, IApplyChangesFields>(nameof(IWorkflowStepFields.Report), new
                                {
                                    Type = WorkflowStepType.Apply,
                                    Omitted = 0,
                                    Changes = Stub.ListFor<IApplyChangesFields>(nameof(IApplyChangesFields.Changes),
                                        new { Address = "aws_s3_bucket.logs", Action = ChangeAction.Create, Outcome = ChangeOutcome.Done, Seconds = (int?)3 },
                                        new { Address = "aws_db_instance.this", Action = ChangeAction.Update, Outcome = ChangeOutcome.Failed, Seconds = (int?)12, Error = "modifying DB Instance: storage too small" },
                                        new { Address = "aws_sqs_queue.jobs", Action = ChangeAction.Create, Outcome = ChangeOutcome.NotReached, Seconds = (int?)null })
                                })
                            }
                            : applyRetryAt is { } due
                                ? new
                                {
                                    Id = Guid.CreateVersion7(),
                                    StepKey = "apply",
                                    Type = WorkflowStepType.Apply,
                                    Status = StepStatus.Pending,
                                    StartedAt = (DateTimeOffset?)DateTimeOffset.UtcNow.AddMinutes(-1),
                                    Reason = "The worker running it went away. It is tried again from the start on the next worker.",
                                    RetryAt = (DateTimeOffset?)due
                                }
                                : (object)new { Id = Guid.CreateVersion7(), StepKey = "apply", Type = WorkflowStepType.Apply, Status = StepStatus.Pending })
                })
        });

        Answers[typeof(IGetWorkflowDetailsResult)] = Stub.Of<IGetWorkflowDetailsResult>(new { Workflow = workflow });
    }

    /// <summary>A resource's teardown whose group waits out the grace its retention declares.</summary>
    private void ATeardownWaitingOutItsGrace()
    {
        var workflow = Stub.For<IGetWorkflowDetailsResult>(nameof(IGetWorkflowDetailsResult.Workflow), new
        {
            Id = WorkflowId,
            Type = WorkflowType.Teardown,
            Title = "Tear down orders-db",
            Status = (AttemptStatus?)AttemptStatus.Running,
            Attempt = 1,
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            Graph = Stub.For<IWorkflowDetailFields>(nameof(IWorkflowDetailFields.Graph), new
            {
                Nodes = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Nodes),
                    new { Key = "start", Label = "Start" },
                    new { Key = "resource-eu", Label = "eu", GroupKey = "resource-eu" }),
                Edges = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Edges),
                    new { From = "start", To = "resource-eu" }),
                Boxes = Stub.ListFor<IWorkflowGraphFields>(nameof(IWorkflowGraphFields.Boxes))
            }),
            Groups = Stub.ListFor<IWorkflowDetailFields>(nameof(IWorkflowDetailFields.Groups),
                new
                {
                    Key = "resource-eu",
                    Label = "Tear down in slot eu",
                    Type = StepGroupType.Teardown,
                    Steps = Stub.ListFor<IWorkflowGroupFields>(nameof(IWorkflowGroupFields.Steps),
                        new { Key = "grace", Label = "Grace", Type = WorkflowStepType.AwaitGrace },
                        new { Key = "resolve", Label = "Resolve", Type = WorkflowStepType.ResolveConfiguration })
                }),
            Executions = Stub.ListFor<IWorkflowDetailFields>(nameof(IWorkflowDetailFields.Executions),
                new
                {
                    Id = ExecutionId,
                    GroupKey = "resource-eu",
                    Status = StepStatus.Waiting,
                    CanBeCancelled = true,
                    Steps = Stub.ListFor<IWorkflowExecutionFields>(nameof(IWorkflowExecutionFields.Steps),
                        new
                        {
                            Id = Guid.CreateVersion7(),
                            StepKey = "grace",
                            Type = WorkflowStepType.AwaitGrace,
                            Status = StepStatus.Waiting,
                            Reason = "Waits out the grace its retention declares before anything is destroyed."
                        },
                        new { Id = Guid.CreateVersion7(), StepKey = "resolve", Type = WorkflowStepType.ResolveConfiguration, Status = StepStatus.Pending })
                })
        });

        Answers[typeof(IGetWorkflowDetailsResult)] = Stub.Of<IGetWorkflowDetailsResult>(new { Workflow = workflow });
    }

    private IRenderedComponent<WorkflowDetails> Details(string? group = null, string? step = null)
    {
        Render<MudPopoverProvider>();

        return Render<WorkflowDetails>(parameters => parameters
            .Add(details => details.WorkflowId, WorkflowId)
            .Add(details => details.Group, group)
            .Add(details => details.Step, step));
    }

    // Why: a notification or a webhook can lead to a drift check retention removed. Shown as nothing at all, or as a
    // stale link, it would read as a broken page; the trail still says it was there, so the page says it was removed, and
    // why.
    [TestMethod]
    public void AWorkflowNoLongerKept_SaysSo_AndWhy()
    {
        Answers[typeof(IGetWorkflowDetailsResult)] = Stub.Of<IGetWorkflowDetailsResult>(new { Workflow = (object?)null });
        Answers[typeof(IGetRemovedWorkflowResult)] = Stub.Of<IGetRemovedWorkflowResult>(new
        {
            RemovedWorkflow = Stub.For<IGetRemovedWorkflowResult>(nameof(IGetRemovedWorkflowResult.RemovedWorkflow), new
            {
                Type = WorkflowType.DriftCheck,
                MadeAt = DateTimeOffset.UtcNow.AddHours(-7),
                Why = "An instance keeps its latest three drift checks."
            })
        });

        var cut = Details();

        cut.WaitForAssertion(() => Assert.Contains("This drift check is no longer kept", cut.Markup));
        Assert.Contains("An instance keeps its latest three drift checks. It was made 7 h ago.", cut.Markup);
    }

    // Why: a link to something that never was says the link may be stale, not that something was removed.
    [TestMethod]
    public void AWorkflowNeverKept_ReadsAsAStaleLink()
    {
        Answers[typeof(IGetWorkflowDetailsResult)] = Stub.Of<IGetWorkflowDetailsResult>(new { Workflow = (object?)null });
        Answers[typeof(IGetRemovedWorkflowResult)] = Stub.Of<IGetRemovedWorkflowResult>(new { RemovedWorkflow = (object?)null });

        var cut = Details();

        cut.WaitForAssertion(() => Assert.Contains("No such workflow here", cut.Markup));
    }

    // Why: a notification about an approval opens the workflow, not a step. Opened on its graph alone, the approver would
    // have to find which group waits for them; the policy step opens with each policy's choice on its row and names the
    // plan it agrees to, a link away, so nobody agrees to a plan without seeing where it is.
    [TestMethod]
    public void TheDetails_OpenTheApprovalTheWorkflowWaitsOn_WithItsActs_AndThePlanItAgreesTo()
    {
        Holding(PermissionNames.AutomationWorkflowsApprove);
        AnUpdateWaitingForApproval();

        var cut = Details();

        cut.WaitForAssertion(() => Assert.Contains("Apply v8", cut.Find(".version-head").TextContent));
        Assert.AreSequenceEqual(["eu", "Gate"], [.. cut.FindAll("a.wf-graph-item .wf-graph-label").Select(node => node.TextContent.Trim()).Order()]);
        Assert.AreEqual("true", cut.Find("a.wf-graph-selected").GetAttribute("aria-current"));
        Assert.Contains("Policy", cut.Find("a.wf-step-selected").TextContent);
        Assert.Contains("It agrees to the plan, 1 to change.", cut.Find(".wf-group-step").TextContent);
        var row = cut.Find(".wf-approval-row");
        Assert.Contains("Production changes", row.TextContent);
        Assert.AreSequenceEqual(["Undecided", "Approve", "Reject"], [.. row.QuerySelectorAll("label").Select(label => label.TextContent.Trim())]);
        Assert.Contains("Submit decisions", cut.Find(".wf-decide").TextContent);
    }

    // Why: the group's title shares its line with the group's status. "northwind/prod / eu" pushed the status onto a
    // line of its own in the narrow column; the environment still has to be said, or two environments' slots read alike.
    [TestMethod]
    public void AGroup_IsTitledByItsNode_WithItsEnvironmentUnderIt()
    {
        AnUpdateWaitingForApproval();

        var cut = Details(group: "slot-eu", step: "plan");

        cut.WaitForAssertion(() => Assert.AreEqual("eu", cut.Find(".wf-group-title").TextContent.Trim()));
        Assert.Contains("northwind/prod", cut.Find(".wf-group-facts").TextContent);
        Assert.AreEqual("eu, northwind/prod", cut.Find("section.wf-group").GetAttribute("aria-label"));
    }

    // Why: an approval's acts are the approval step's. Drawn over every step, Approve sat beside a log or an output table,
    // where it read as agreeing to whatever was on screen.
    [TestMethod]
    public void TheApprovalsActs_AreNotOnTheOtherSteps()
    {
        Holding(PermissionNames.AutomationWorkflowsApprove);
        AnUpdateWaitingForApproval();

        var cut = Details(group: "slot-eu", step: "plan");

        // The heading says what the step found, not its name: the steps beside it name the step open.
        cut.WaitForAssertion(() => Assert.AreEqual("1 to change", cut.Find(".wf-step-title").TextContent.Trim()));
        Assert.IsFalse(cut.FindAll("button").Any(button => button.TextContent.Trim() == "Approve"));
    }

    // Why: Cancel stops what the group is doing, so it sits on the step at work, as Approve sits on the approval. Under
    // the list of steps it read as an act on the group the API knows and the reader does not.
    [TestMethod]
    public void Cancel_SitsOnTheStepAtWork()
    {
        Holding(PermissionNames.AutomationWorkflowsApprove, PermissionNames.AutomationWorkflowsCancel);
        AnUpdateWaitingForApproval();

        var cut = Details();

        cut.WaitForAssertion(() => Assert.Contains("Policy", cut.Find("nav.wf-steps a[aria-current]").TextContent));
        Assert.IsTrue(cut.FindAll(".wf-step-head button").Any(button => button.TextContent.Trim() == "Cancel"));
    }

    [TestMethod]
    public void Cancel_IsNotOnAStepThatIsNotAtWork()
    {
        Holding(PermissionNames.AutomationWorkflowsApprove, PermissionNames.AutomationWorkflowsCancel);
        AnUpdateWaitingForApproval();

        var cut = Details(group: "slot-eu", step: "plan");

        cut.WaitForAssertion(() => Assert.AreEqual("1 to change", cut.Find(".wf-step-title").TextContent.Trim()));
        Assert.IsFalse(cut.FindAll("button").Any(button => button.TextContent.Trim() == "Cancel"));
    }

    // Why: a grace protects what stands from a teardown asked for by mistake, and whoever may tear the placement down
    // may decide it need not be waited out. The act sits on the grace it ends, and only for someone who may start work.
    [TestMethod]
    public void SkipTheGrace_SitsOnAGraceBeingWaitedOut_ForWhoeverMayStartWork()
    {
        Holding(PermissionNames.AutomationWorkflowsWrite, PermissionNames.AutomationWorkflowsCancel);
        ATeardownWaitingOutItsGrace();

        var cut = Details(group: "resource-eu", step: "grace");

        cut.WaitForAssertion(() => Assert.IsTrue(
            cut.FindAll(".wf-step-head button").Any(button => button.TextContent.Trim() == "Skip the grace")));
    }

    [TestMethod]
    public void SkipTheGrace_IsNotOfferedWithoutTheRightToStartWork()
    {
        Holding(PermissionNames.AutomationWorkflowsCancel);
        ATeardownWaitingOutItsGrace();

        var cut = Details(group: "resource-eu", step: "grace");

        cut.WaitForAssertion(() => Assert.IsTrue(cut.FindAll(".wf-step-head button").Any(button => button.TextContent.Trim() == "Cancel")));
        Assert.IsFalse(cut.FindAll("button").Any(button => button.TextContent.Trim() == "Skip the grace"));
    }

    // Why: the policy step holds the approvals, so the steps read as one list in the order they run. Headings over a
    // plan, an approval and an apply named a step that no longer exists.
    [TestMethod]
    public void AGroupsSteps_AreOneList_InTheOrderTheyRun()
    {
        AnUpdateWaitingForApproval();

        var cut = Details();

        cut.WaitForAssertion(() => Assert.HasCount(3, cut.FindAll(".wf-step-label")));
        Assert.IsEmpty(cut.FindAll(".wf-section-head"));
        Assert.AreSequenceEqual(
            ["Plan", "Policy", "Apply"], [.. cut.FindAll(".wf-step-label").Select(element => element.TextContent.Trim())]);
        // How many agreed is said in the policy step's head, where it is open; the steps beside it say only their time.
        Assert.AreEqual("0 of 1", cut.Find(".wf-step-title").TextContent.Trim());
    }

    // Why: every step's details are drawn the same way — how it stands, what it found, how long — so a reader never
    // looks for the same thing in two places; and the steps beside them say the same of each, their time.
    [TestMethod]
    public void EveryStep_IsDrawnInOneFrame_AndTheStepsSayTheirTime()
    {
        AnUpdateWaitingForApproval(applyFailed: true);

        var cut = Details(group: "slot-eu", step: "apply");

        cut.WaitForAssertion(() => Assert.IsNotNull(cut.Find(".wf-frame .wf-step-head")));
        Assert.Contains("Failed", cut.Find(".wf-step-head").TextContent);
        Assert.AreEqual("error", cut.Find(".wf-step-notice").ClassList.Single(name => name.StartsWith("wf-step-notice-", StringComparison.Ordinal))["wf-step-notice-".Length..]);
        Assert.IsFalse(
            cut.FindAll("a.wf-step .wf-step-summary").Any(summary => summary.TextContent.Contains('+') || summary.TextContent.Contains('~')),
            "The steps say their time, never what they found.");
    }

    // Why: while a step waits for the next worker, nothing else on the page moves. A step that said only "retrying"
    // read as stuck for the minutes the wait takes; it counts down to the try the server says is due, and says when.
    [TestMethod]
    public void AStepWaitingToBeTriedAgain_CountsDownToTheNextTry_AndSaysWhen()
    {
        var due = DateTimeOffset.UtcNow.AddMinutes(4);
        AnUpdateWaitingForApproval(applyRetryAt: due);

        var cut = Details(group: "slot-eu", step: "apply");

        cut.WaitForAssertion(() => Assert.Contains("tried again in 3m", cut.Find(".wf-step-head").TextContent));
        Assert.Contains($"due at about {WorkflowPresentation.When(due)}", cut.Find(".wf-step-notice").TextContent);
        Assert.IsTrue(
            cut.FindAll("a.wf-step .wf-step-summary").Any(summary => summary.TextContent.StartsWith("retry in 3m", StringComparison.Ordinal)));

        var before = cut.Find(".wf-step-head").TextContent;
        cut.WaitForAssertion(
            () => Assert.AreNotEqual(before, cut.Find(".wf-step-head").TextContent, "The countdown moves while the step waits."),
            TimeSpan.FromSeconds(3));
    }

    // Why: the next worker plans again before the step runs, so a step stays waiting a little past the time it was due.
    // A bare "retrying" then stood still again; the time since it was due keeps moving, and says only what the server
    // said, not what the next worker is doing.
    [TestMethod]
    public void AStepPastTheTimeOfItsNextTry_CountsUpFromIt()
    {
        AnUpdateWaitingForApproval(applyRetryAt: DateTimeOffset.UtcNow.AddSeconds(-8));

        var cut = Details(group: "slot-eu", step: "apply");

        cut.WaitForAssertion(() => Assert.MatchesRegex(@"due \d+s ago", cut.Find(".wf-step-head").TextContent));
        Assert.IsTrue(
            cut.FindAll("a.wf-step .wf-step-summary").Any(summary => summary.TextContent.Trim().StartsWith("due ", StringComparison.Ordinal)));
    }

    // Why: the server says who may approve. A button shown to somebody it refuses is a button that fails.
    [TestMethod]
    public void TheApproveButton_IsOffered_OnlyWhereTheServerSaysTheReaderMayApprove()
    {
        Holding(PermissionNames.AutomationWorkflowsApprove);
        AnUpdateWaitingForApproval(canApprove: false);

        var cut = Details();

        cut.WaitForAssertion(() => Assert.Contains("Policy", cut.Find("nav.wf-steps a[aria-current]").TextContent));
        Assert.IsFalse(cut.FindAll("button").Any(button => button.TextContent.Trim() == "Approve"));
    }

    // Why: what a plan changes is what a reader approves. Its list names each resource and says how many more there are,
    // so a long plan is not read as a short one.
    [TestMethod]
    public void APlansStep_ListsEachResourceItChanges_AndHowManyMore()
    {
        AnUpdateWaitingForApproval();

        var cut = Details(group: "slot-eu", step: "plan");

        cut.WaitForAssertion(() => Assert.Contains("aws_db_instance.this", cut.Find(".wf-changes").TextContent));
        Assert.Contains("update", cut.Find(".wf-changes-row").TextContent);
        Assert.Contains("And 3 more", cut.Find(".wf-group-step").TextContent);
    }

    // Why: an apply that stopped part of the way left some resources made. Its step says, resource by resource, what was
    // done, what failed and what was never reached, so a reader knows what stands before trying again.
    [TestMethod]
    public void AnApplyThatFailed_SaysWhatItDidToEachResource_AndHowFarItGot()
    {
        AnUpdateWaitingForApproval(applyFailed: true);

        var cut = Details(group: "slot-eu", step: "apply");

        cut.WaitForAssertion(() => Assert.HasCount(3, cut.FindAll(".wf-changes-row")));
        Assert.AreEqual("1 of 3 done, 1 failed, 1 not reached", cut.Find(".wf-step-title").TextContent.Trim());
        var rows = cut.FindAll(".wf-changes-row").Select(row => Normalised(row.TextContent)).ToList();
        Assert.Contains("done · 3s", rows[0]);
        Assert.Contains("failed · 12s", rows[1]);
        Assert.EndsWith("not reached", rows[2]);
        Assert.AreEqual(
            "modifying DB Instance: storage too small", cut.FindAll(".wf-changes-row")[1].QuerySelector(".wf-changes-error")!.TextContent,
            "A resource's own error is in its row.");
        Assert.Contains("terraform apply failed.", cut.Find(".wf-step-notice").TextContent);
    }

    private static string Normalised(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
