using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// What one step reports, drawn in its type's shape: the objects a chart's upgrade changed, what a policy step asks and
/// who has agreed, and where a provision stands in its environment's line.
/// </summary>
[TestClass]
public sealed class WorkflowStepReportTests : PortalTestContext
{
    // Why: a reader finds a Kubernetes object in the cluster by its namespace and name, then its API version and kind. Run
    // together into one address the API version is missing; in four narrow columns every word broke.
    [TestMethod]
    public void AnUpgradesObjects_AreNamedByNamespaceAndName_WithTheirApiVersionAndKindUnder_AndHowEachEnded()
    {
        // Given
        var step = Stub.Of<IWorkflowStepFields>(new
        {
            Id = Guid.CreateVersion7(),
            StepKey = "upgrade",
            Type = WorkflowStepType.Upgrade,
            Status = StepStatus.Succeeded,
            Report = Stub.ForShape<IWorkflowStepFields, IUpgradeChangesFields>(nameof(IWorkflowStepFields.Report), new
            {
                Type = WorkflowStepType.Upgrade,
                Omitted = 0,
                Changes = Stub.ListFor<IUpgradeChangesFields>(nameof(IUpgradeChangesFields.Changes),
                    new
                    {
                        Address = "shop/Deployment/checkout",
                        Action = ChangeAction.Update,
                        Outcome = ChangeOutcome.Done,
                        Seconds = (int?)null,
                        Kubernetes = Stub.For<IAppliedChangeFields>(nameof(IAppliedChangeFields.Kubernetes), new
                        {
                            ApiVersion = "apps/v1",
                            Kind = "Deployment",
                            Namespace = "shop",
                            Name = "checkout"
                        })
                    })
            })
        });

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step));

        // Then
        var headings = cut.FindAll(".wf-changes-table th").Select(heading => heading.TextContent.Trim()).ToList();
        Assert.AreSequenceEqual(["Object", "Action", "Result"], headings);
        var row = cut.Find(".wf-changes-row");
        Assert.AreEqual("shop/checkout", row.QuerySelector(".wf-changes-name")!.TextContent.Trim());
        Assert.AreEqual("apps/v1/Deployment", row.QuerySelector(".wf-changes-kind")!.TextContent.Trim());
        var cells = row.QuerySelectorAll("td").Select(cell => cell.TextContent.Trim()).ToList();
        Assert.AreSequenceEqual(["update", "done"], cells.Skip(1).ToList());
    }

    /// <summary>A drift check's step, its report holding the resources given.</summary>
    private static IWorkflowStepFields DriftStep(object[] drifted, object[] unchanged, int omitted = 0) =>
        Stub.Of<IWorkflowStepFields>(new
        {
            Id = Guid.CreateVersion7(),
            StepKey = "drift",
            Type = WorkflowStepType.CheckDrift,
            Status = StepStatus.Succeeded,
            Report = Stub.ForShape<IWorkflowStepFields, IDriftReportFields>(nameof(IWorkflowStepFields.Report), new
            {
                Type = WorkflowStepType.CheckDrift,
                Omitted = omitted,
                Drifted = Stub.ListFor<IDriftReportFields>(nameof(IDriftReportFields.Drifted), drifted),
                UnchangedOmitted = 0,
                Unchanged = Stub.ListFor<IDriftReportFields>(nameof(IDriftReportFields.Unchanged), unchanged)
            })
        });

    private static object Drifted(string address, DriftChange change, string[] attributes, string? before, string? after,
        params string[] sensitive) =>
        new
        {
            Address = address,
            Change = change,
            Attributes = (IReadOnlyList<string>)attributes,
            Before = before,
            After = after,
            Sensitive = (IReadOnlyList<string>)sensitive
        };

    private static object Unchanged(string address, string? values) =>
        new { Address = address, Values = values, Sensitive = (IReadOnlyList<string>)[] };

    // Why: a drift check's report is read as Terraform's own output is: what changed outside it first, and what its state
    // held against what was found. A resource found gone must read apart from one found changed, and a value Terraform
    // marks sensitive is said only to have changed. Only the first panel opens, so a long report draws one editor.
    [TestMethod]
    public void ADriftCheckThatFoundDrift_ListsWhatChangedFirst_AndOpensOnlyTheFirst()
    {
        // Given
        var step = DriftStep(
            [
                Drifted("aws_s3_bucket.this", DriftChange.Changed, ["acl", "password"], """{"acl":"private"}""",
                    """{"acl":"public-read"}""", "password"),
                Drifted("aws_iam_role.reader", DriftChange.Gone, [], """{"name":"reader"}""", null)
            ],
            [Unchanged("aws_a_first.this", """{"enabled":true}""")],
            omitted: 2);

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step));

        // Then
        var heads = cut.FindAll(".resource-panel-head").Select(head => head.TextContent.Trim()).ToList();
        Assert.HasCount(3, heads);
        Assert.Contains("aws_iam_role.reader", heads[0]);
        Assert.EndsWith("deleted", heads[0]);
        Assert.EndsWith("drifted", heads[1]);
        Assert.DoesNotContain("acl", heads[1]);
        Assert.AreEqual("aws_a_first.this", heads[2]);
        Assert.Contains("4 changed outside Lembos. 5 resources checked.", cut.Markup);
        Assert.Contains("And 2 more", cut.Markup);

        var sides = cut.FindAll(".code-diff-body").Select(side => side.TextContent).ToList();
        Assert.AreSequenceEqual(["name = \"reader\"", string.Empty], sides);
        Assert.IsEmpty(cut.FindAll(".code-body"));

        // When
        cut.FindAll(".resource-panel .mud-expand-panel-header")[1].Click();

        // Then
        sides = [.. cut.FindAll(".code-diff-body").Select(side => side.TextContent)];
        Assert.HasCount(4, sides);
        Assert.Contains("password = (sensitive value)", sides[2]);
        Assert.Contains("password = (sensitive value) # changed", sides[3]);
    }

    // Why: a change a rule of the blueprint version leaves out is not drift, but a value that moved with no word would
    // read as the report being wrong. So it is shown as a diff, under "not counted", before the resources that did not
    // change, with the rule that leaves it out and why.
    [TestMethod]
    public void AChangeARuleLeavesOut_IsShownAsNotCounted_WithItsRule()
    {
        // Given
        var step = DriftStep(
            [],
            [
                Unchanged("aws_a_first.this", """{"enabled":true}"""),
                new
                {
                    Address = "aws_autoscaling_group.web",
                    Values = """{"desired_capacity":5}""",
                    Before = """{"desired_capacity":2}""",
                    Sensitive = (IReadOnlyList<string>)[],
                    LeftOut = Stub.ListFor<IUnchangedResourceFields>(
                        nameof(IUnchangedResourceFields.LeftOut), new { Path = "desired_capacity", Rule = "every aws_autoscaling_group" })
                }
            ]);

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step));

        // Then
        var heads = cut.FindAll(".resource-panel-head").Select(head => head.TextContent.Trim()).ToList();
        Assert.Contains("aws_autoscaling_group.web", heads[0]);
        Assert.EndsWith("not counted", heads[0]);
        Assert.Contains(
            "Nothing was changed outside Lembos. 1 changed only where a rule leaves it out or the provider alone sets it, so it is not counted.",
            cut.Markup);
        var sides = cut.FindAll(".code-diff-body").Select(side => side.TextContent).ToList();
        Assert.AreSequenceEqual(["desired_capacity = 2", "desired_capacity = 5"], sides);
        Assert.Contains("out of every aws_autoscaling_group, since something other than the module is meant to change it", cut.Markup);
    }

    // Why: a read-only attribute is not the blueprint's to leave out, so the report does not say a rule left it out: it
    // says the provider sets it and no apply changes it back, which is why it is not drift.
    [TestMethod]
    public void AReadOnlyChange_IsShownAsNotCounted_SayingTheProviderSetsIt()
    {
        // Given
        var step = DriftStep(
            [],
            [
                new
                {
                    Address = "aws_db_instance.this",
                    Values = """{"latest_restorable_time":"2026-12-06T21:00:08Z"}""",
                    Before = """{"latest_restorable_time":"2026-12-06T20:54:31Z"}""",
                    Sensitive = (IReadOnlyList<string>)[],
                    LeftOut = Stub.ListFor<IUnchangedResourceFields>(nameof(IUnchangedResourceFields.LeftOut),
                        new { Path = "latest_restorable_time", Rule = "every aws_db_instance", ReadOnly = true })
                }
            ]);

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step));

        // Then
        var said = System.Text.RegularExpressions.Regex.Replace(cut.Find(".drift-attribute-names").TextContent, @"\s+", " ").Trim();
        Assert.AreEqual(
            "Not counted as drift: latest_restorable_time is read only. The provider sets it, and no apply changes it back.",
            said);
        Assert.DoesNotContain("leaves", said);
    }

    // Why: a clean check still lists what it read, the first resource open as its values; the rest open one at a time
    // or all at once, and a closed panel draws no editor. Nothing calls a resource "in sync", a word that reads as Argo
    // CD's sync rather than as drift.
    [TestMethod]
    public void ADriftCheckThatFoundNothing_OpensTheFirstResource_UntilTheReaderOpensTheRest()
    {
        // Given
        var step = DriftStep([], [Unchanged("aws_db_instance.this", """{"engine":"postgres"}"""), Unchanged("aws_kms_key.this", null)]);

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step));

        // Then
        Assert.Contains("Nothing was changed outside Lembos. 2 resources checked.", cut.Markup);
        Assert.DoesNotContain("in sync", cut.Markup);
        Assert.AreEqual("engine = \"postgres\"", cut.Find(".code-body").TextContent);
        Assert.DoesNotContain("Its values are not kept here.", cut.Markup);
        Assert.AreEqual("Collapse all", cut.Find(".resource-panels-bar button").TextContent.Trim());

        // When
        cut.Find(".resource-panels-bar button").Click();

        // Then
        Assert.HasCount(2, cut.FindAll(".resource-panel-head"));
        Assert.IsEmpty(cut.FindAll(".code-body"));
        Assert.AreEqual("Expand all", cut.Find(".resource-panels-bar button").TextContent.Trim());

        // When
        cut.Find(".resource-panels-bar button").Click();

        // Then
        Assert.AreEqual("engine = \"postgres\"", cut.Find(".code-body").TextContent);
        Assert.Contains("Its values are not kept here. The log has them.", cut.Markup);
    }

    // Why: a check made before the unchanged resources were listed names only what changed, so it cannot say how many
    // resources it read; a count of the changed ones alone would read as every resource having changed. Without values
    // there is no diff, so what changed is said by name.
    [TestMethod]
    public void ADriftCheckThatListedOnlyWhatChanged_SaysNoTotal()
    {
        // Given
        var step = DriftStep([Drifted("aws_s3_bucket.this", DriftChange.Changed, ["acl"], null, null)], []);

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step));

        // Then
        Assert.Contains("1 changed outside Lembos.", cut.Markup);
        Assert.DoesNotContain("checked", cut.Markup);
        Assert.AreEqual("acl", cut.Find(".resource-panel .drift-attribute-names").TextContent);
        Assert.Contains("Its values are not kept here. The log has them.", cut.Markup);
    }

    // Why: a resource the state lost was not changed and not deleted, as far as anybody knows. Shown as either, a person
    // would look for a change nobody made, or make a second one beside it.
    [TestMethod]
    public void AResourceTheStateNoLongerRecords_IsSaidToBeNotInTheState()
    {
        // Given
        var step = DriftStep([Drifted("aws_iam_role.reader", DriftChange.OutsideState, [], """{"name":"reader"}""", null)], []);

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step));

        // Then
        Assert.EndsWith("not in the state", cut.Find(".resource-panel-head").TextContent.Trim());
        Assert.AreEqual(string.Empty, cut.FindAll(".code-diff-body").Last().TextContent);
    }

    // Why: a chart's object is read as Argo CD shows it: whole, as YAML, the release's side against what was found. One
    // the release does not install reads "extra", with nothing on the release's side, so it is not taken for a change.
    [TestMethod]
    public void AChartsObjects_AreYaml_AgainstTheRelease_AndAnExtraOneSaysSo()
    {
        // Given
        object Named(string kind, string name) =>
            Stub.For<IDriftedResourceFields>(nameof(IDriftedResourceFields.Kubernetes), new { ApiVersion = "v1", Kind = kind, Namespace = "shop", Name = name });
        var step = DriftStep(
            [
                new
                {
                    Address = "shop/ServiceAccount/stray", Change = DriftChange.Extra, Attributes = (IReadOnlyList<string>)[],
                    Before = (string?)null, After = """{"kind":"ServiceAccount","metadata":{"name":"stray"}}""",
                    Sensitive = (IReadOnlyList<string>)[], Kubernetes = Named("ServiceAccount", "stray")
                }
            ],
            []);

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step));

        // Then
        Assert.EndsWith("extra", cut.Find(".resource-panel-head").TextContent.Trim());
        Assert.Contains("− In the release", cut.Markup);
        var sides = cut.FindAll(".code-diff-body").Select(side => side.TextContent).ToList();
        Assert.AreEqual(string.Empty, sides[0]);
        Assert.AreEqual("kind: ServiceAccount\nmetadata:\n  name: stray", sides[1]);
    }

    // Why: a check of an instance with nothing in it still says plainly that nothing changed, rather than drawing an empty
    // list that reads as a report that failed to load.
    [TestMethod]
    public void ADriftCheckThatReadNothing_SaysSo()
    {
        // Given / When
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, DriftStep([], [])));

        // Then
        Assert.Contains("Nothing was changed outside Lembos.", cut.Markup);
        Assert.IsEmpty(cut.FindAll(".resource-panel"));
        Assert.IsEmpty(cut.FindAll(".resource-panels-bar button"));
    }

    // Why: a policy step no policy applies to is passed over, and its notice says why. Said again under it, the step read
    // as two findings.
    [TestMethod]
    public void APolicyStepPassedOver_SaysNoPolicyAppliesOnlyInItsNotice()
    {
        // Given
        var step = Stub.Of<IWorkflowStepFields>(new
        {
            Id = Guid.CreateVersion7(),
            StepKey = "policy",
            Type = WorkflowStepType.EvaluatePolicy,
            Status = StepStatus.Inactive,
            Reason = "No policy applies here.",
            Report = Stub.ForShape<IWorkflowStepFields, IPolicyReportFields>(nameof(IWorkflowStepFields.Report), new
            {
                Type = WorkflowStepType.EvaluatePolicy,
                Checkpoints = (IReadOnlyList<PolicyEvaluationPhase>)[PolicyEvaluationPhase.OnPlan],
                Blocks = false
            })
        });

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step));

        // Then
        Assert.DoesNotContain("No policy applies here.", cut.Markup);
        Assert.Contains("Asks the on-plan rules that apply here.", cut.Markup);
    }

    /// <summary>A policy step waiting for two policies' people; the reader may decide the second only where it says so.</summary>
    private static IWorkflowStepFields WaitingForPeople(Guid guard, Guid review, bool reviewDecidable) =>
        Stub.Of<IWorkflowStepFields>(new
        {
            Id = Guid.CreateVersion7(),
            StepKey = "policy",
            Type = WorkflowStepType.EvaluatePolicy,
            Status = StepStatus.Waiting,
            Reason = "Waiting for 1 approver for Production guard.",
            Report = Stub.ForShape<IWorkflowStepFields, IPolicyReportFields>(nameof(IWorkflowStepFields.Report), new
            {
                Type = WorkflowStepType.EvaluatePolicy,
                Checkpoints = (IReadOnlyList<PolicyEvaluationPhase>)[PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy],
                Blocks = false,
                Verdicts = Stub.ListFor<IPolicyReportFields>(nameof(IPolicyReportFields.Verdicts),
                    new { PolicyId = guard, PolicyName = "Production guard", Outcome = PolicyOutcome.Pass, RequiresApproval = true, RequiredApprovals = 2 },
                    new { PolicyId = review, PolicyName = "Signed builds", Outcome = PolicyOutcome.Warn, RuleSummary = "the build is signed", RequiresApproval = true, RequiredApprovals = 1 }),
                Checks = Stub.ListFor<IPolicyReportFields>(nameof(IPolicyReportFields.Checks),
                    new { PolicyId = review, PolicyName = "Signed builds", Outcome = PolicyOutcome.Warn, RuleSummary = "the build is signed", RequiresApproval = true, RequiredApprovals = 1 }),
                Approvals = Stub.For<IPolicyReportFields>(nameof(IPolicyReportFields.Approvals), new
                {
                    Owed = Stub.ListFor<IPolicyApprovalsFields>(nameof(IPolicyApprovalsFields.Owed),
                        new
                        {
                            PolicyId = guard,
                            PolicyName = "Production guard",
                            Scope = ApproverScope.OwningGroupAndAbove,
                            Required = 2,
                            Collected = 1,
                            Outstanding = 1,
                            CanApprove = true,
                            CanReject = true,
                            CannotApproveBecause = (string?)null
                        },
                        new
                        {
                            PolicyId = review,
                            PolicyName = "Signed builds",
                            Scope = ApproverScope.OwningGroup,
                            Required = 1,
                            Collected = 0,
                            Outstanding = 1,
                            CanApprove = reviewDecidable,
                            CanReject = reviewDecidable,
                            CannotApproveBecause = reviewDecidable ? null : "Only members of Checkout Squad may approve this for Signed builds."
                        })
                })
            })
        });

    // Why: a policy suspended while the step waited passed the step with nobody agreeing. Without its row the step read
    // "asks 1" and "It agrees to the plan", as if somebody had.
    [TestMethod]
    public void APolicySuspendedWhileTheStepWaited_KeepsItsRow_SayingWhyNobodyAgreed()
    {
        // Given
        var guard = Guid.CreateVersion7();
        var step = Stub.Of<IWorkflowStepFields>(new
        {
            Id = Guid.CreateVersion7(),
            StepKey = "policy",
            Type = WorkflowStepType.EvaluatePolicy,
            Status = StepStatus.Succeeded,
            Report = Stub.ForShape<IWorkflowStepFields, IPolicyReportFields>(nameof(IWorkflowStepFields.Report), new
            {
                Type = WorkflowStepType.EvaluatePolicy,
                Checkpoints = (IReadOnlyList<PolicyEvaluationPhase>)[PolicyEvaluationPhase.OnPlan],
                Blocks = false,
                Verdicts = Stub.ListFor<IPolicyReportFields>(nameof(IPolicyReportFields.Verdicts),
                    new { PolicyId = guard, PolicyName = "Production guard", Outcome = PolicyOutcome.Pass, RequiresApproval = true, RequiredApprovals = 1 }),
                Asks = Stub.ListFor<IPolicyReportFields>(nameof(IPolicyReportFields.Asks),
                    new { PolicyId = guard, PolicyName = "Production guard", Required = 1, Scope = ApproverScope.OwningGroupAndAbove }),
                Approvals = Stub.For<IPolicyReportFields>(nameof(IPolicyReportFields.Approvals), new
                {
                    IsMet = true,
                    Released = Stub.ListFor<IPolicyApprovalsFields>(nameof(IPolicyApprovalsFields.Released),
                        new { PolicyId = guard, PolicyName = "Production guard", Because = "was suspended: Under review." })
                })
            })
        });

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step));

        // Then
        var row = cut.Find(".wf-approval-row");
        Assert.AreEqual("released", row.QuerySelector(".wf-outcome")!.TextContent);
        Assert.Contains("Production guard", row.TextContent);
        Assert.Contains("was suspended: Under review.", row.TextContent);
        Assert.IsEmpty(cut.FindAll(".wf-approval-acts"));
        Assert.AreEqual("released", WorkflowPresentation.StepSummary(step));
    }

    // Why: each policy that asks for people is agreed to on its own, so each has its row with its count, whom it asks and
    // the reader's choice for it, or the server's reason they have none: a row with no act and no reason left the person
    // who asked for the work wondering why. A rule that checks the work is listed apart, so "passes" never sits beside an
    // approval still owed.
    [TestMethod]
    public void APolicyStepWaitingForPeople_HasARowPerPolicyWithItsChoiceOrWhyNot_AndItsChecksApart()
    {
        // Given
        Holding(PermissionNames.AutomationWorkflowsApprove);

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters
            .Add(report => report.Step, WaitingForPeople(Guid.CreateVersion7(), Guid.CreateVersion7(), reviewDecidable: false))
            .Add(report => report.CanAct, true));

        // Then
        var rows = cut.FindAll(".wf-approval-row");
        Assert.HasCount(2, rows);
        Assert.Contains("1 of 2", rows[0].TextContent);
        Assert.Contains("2 approvers from the group that owns the work or a group above it", rows[0].TextContent);
        Assert.AreSequenceEqual(
            ["Undecided", "Approve", "Reject"], [.. rows[0].QuerySelectorAll("label").Select(label => label.TextContent.Trim())]);
        Assert.Contains("1 approver from the group that owns the work", rows[1].TextContent);
        Assert.Contains("Only members of Checkout Squad may approve this for Signed builds.", rows[1].TextContent);
        Assert.IsEmpty(rows[1].QuerySelectorAll("input[type=radio]"));

        var checks = cut.FindAll("section[aria-label='Checks'] .wf-verdict");
        Assert.AreEqual("warns", checks.Single().QuerySelector(".wf-outcome")!.TextContent.Trim());
    }

    // Why: no single press decides anything. Choosing marks a row; only Submit sends, every row at once, and a no is not
    // sent without its reason. A Reject beside an Approve on every row was one stray press from ending the step.
    [TestMethod]
    public async Task Decisions_AreSentTogether_AndANoWaitsForItsReason()
    {
        // Given
        var guard = Guid.CreateVersion7();
        var review = Guid.CreateVersion7();
        StepDecisions? sent = null;
        Holding(PermissionNames.AutomationWorkflowsApprove);
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters
            .Add(report => report.Step, WaitingForPeople(guard, review, reviewDecidable: true))
            .Add(report => report.CanAct, true)
            .Add(report => report.Decide, decided =>
            {
                sent = decided;
                return Task.FromResult(true);
            }));
        var submit = () => cut.Find(".wf-decide button");

        // When: the first is approved and the second refused, with no reason yet
        Assert.IsTrue(submit().HasAttribute("disabled"));
        await Choose(cut, row: 0, "Approve");
        await Choose(cut, row: 1, "Reject");

        // Then: nothing is sent, and the no waits for its reason
        Assert.IsNull(sent);
        Assert.IsTrue(submit().HasAttribute("disabled"));

        // When: the reason is given and the decisions sent
        await cut.Find(".wf-decide textarea").InputAsync(new ChangeEventArgs { Value = "Signature missing." });
        await submit().ClickAsync(new MouseEventArgs());

        // Then
        Assert.IsNotNull(sent);
        Assert.AreSequenceEqual(
            [(guard, "Approve"), (review, "Reject")],
            [.. sent.Decisions.Select(decision => (decision.PolicyId, decision.Decision))]);
        Assert.AreEqual(("Signature missing.", true), (sent.Note, sent.RefusesAny));
    }

    // Why: a choice is taken back as easily as it is made. With only Approve and Reject, a Reject picked on a row whose
    // Approve was off could not be undone: the form demanded a reason for a no the reader never meant.
    [TestMethod]
    public async Task AChoice_CanBeTakenBack_ToUndecided()
    {
        // Given
        StepDecisions? sent = null;
        Holding(PermissionNames.AutomationWorkflowsApprove);
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters
            .Add(report => report.Step, WaitingForPeople(Guid.CreateVersion7(), Guid.CreateVersion7(), reviewDecidable: true))
            .Add(report => report.CanAct, true)
            .Add(report => report.Decide, decided =>
            {
                sent = decided;
                return Task.FromResult(true);
            }));

        // When
        await Choose(cut, row: 0, "Reject");
        var asked = cut.Find(".wf-decide").TextContent;
        await Choose(cut, row: 0, "Undecided");

        // Then
        Assert.Contains("Reason", asked);
        Assert.DoesNotContain("Reason", cut.Find(".wf-decide").TextContent);
        Assert.IsTrue(cut.Find(".wf-decide button").HasAttribute("disabled"));
        Assert.IsNull(sent);
    }

    /// <summary>Picks a row's choice by its label, as a reader clicks it.</summary>
    private static Task Choose(IRenderedComponent<WorkflowStepReport> cut, int row, string choice) =>
        cut.FindAll(".wf-approval-row")[row].QuerySelectorAll("label")
            .Single(label => label.TextContent.Trim() == choice)
            .QuerySelector("input[type=radio]")!
            .ClickAsync(new MouseEventArgs());

    // Why: a preview never asks anybody, yet its policy step should still say what the update would ask, policy by policy.
    [TestMethod]
    public void APolicyStepThatNeverAsked_ListsWhatEachPolicyWouldAsk_WithoutActs()
    {
        // Given
        var step = Stub.Of<IWorkflowStepFields>(new
        {
            Id = Guid.CreateVersion7(),
            StepKey = "policy",
            Type = WorkflowStepType.EvaluatePolicy,
            Status = StepStatus.Succeeded,
            Report = Stub.ForShape<IWorkflowStepFields, IPolicyReportFields>(nameof(IWorkflowStepFields.Report), new
            {
                Type = WorkflowStepType.EvaluatePolicy,
                Checkpoints = (IReadOnlyList<PolicyEvaluationPhase>)[PolicyEvaluationPhase.OnPlan, PolicyEvaluationPhase.BeforeDeploy],
                Blocks = false,
                Verdicts = Stub.ListFor<IPolicyReportFields>(nameof(IPolicyReportFields.Verdicts),
                    new { PolicyId = Guid.CreateVersion7(), PolicyName = "Production guard", Outcome = PolicyOutcome.Pass, RequiresApproval = true, RequiredApprovals = 1 }),
                Checks = Stub.ListFor<IPolicyReportFields>(nameof(IPolicyReportFields.Checks)),
                Asks = Stub.ListFor<IPolicyReportFields>(nameof(IPolicyReportFields.Asks),
                    new { PolicyId = Guid.CreateVersion7(), PolicyName = "Production guard", Required = 1, Scope = ApproverScope.OwningGroupAndAbove })
            })
        });

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step).Add(report => report.CanAct, true));

        // Then
        var row = cut.Find(".wf-approval-row");
        Assert.AreEqual("asks 1", row.QuerySelector(".wf-outcome")!.TextContent.Trim());
        Assert.IsEmpty(row.QuerySelectorAll("button"));
        Assert.IsEmpty(cut.FindAll("section[aria-label='Checks']"));
    }

    // Why: a provision waiting for its turn said nothing of where it stood, so a reader could not tell a short wait
    // from a long one. Once its turn came, it says whether anything was ahead of it.
    [TestMethod]
    [DataRow(nameof(StepStatus.Waiting), 1, false, "2nd in line: 1 provision of this environment ahead of it.")]
    [DataRow(nameof(StepStatus.Waiting), 2, false, "3rd in line: 2 provisions of this environment ahead of it.")]
    [DataRow(nameof(StepStatus.Succeeded), 0, false, "Its turn came at once: nothing was ahead of it.")]
    [DataRow(nameof(StepStatus.Succeeded), 0, true, "Its turn came once the work ahead of it had finished.")]
    public void AQueueStep_SaysWhereItStandsInLine(string status, int ahead, bool waited, string said)
    {
        // Given
        var step = Stub.Of<IWorkflowStepFields>(new
        {
            Id = Guid.CreateVersion7(),
            StepKey = "queue",
            Type = WorkflowStepType.AwaitQueue,
            Status = Enum.Parse<StepStatus>(status),
            Report = Stub.ForShape<IWorkflowStepFields, IAwaitQueueReportFields>(nameof(IWorkflowStepFields.Report), new
            {
                Type = WorkflowStepType.AwaitQueue,
                Ahead = ahead,
                Busy = 0,
                Waited = waited
            })
        });

        // When
        Render<MudPopoverProvider>();
        var cut = Render<WorkflowStepReport>(parameters => parameters.Add(report => report.Step, step));

        // Then
        Assert.AreEqual(said, cut.Find(".wf-report-line").TextContent.Trim());
    }
}
