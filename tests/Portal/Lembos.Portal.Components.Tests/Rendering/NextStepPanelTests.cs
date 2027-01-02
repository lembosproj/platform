using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Workflows;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The one next step as a page shows it: the server decides the step and each resource's choice, and the panel offers
/// those buttons and no others (ADR012).
/// </summary>
[TestClass]
public class NextStepPanelTests : PortalTestContext
{
    private const string Subnet = "module.this.azurerm_subnet.a";

    private readonly List<string> _adopted = [];
    private readonly List<string> _replaced = [];
    private readonly List<IReadOnlyList<string>> _redeployed = [];
    private int _retries;

    private static object Resource(AdoptionChoice choice, string? reason = null) => new
    {
        GroupKey = "slot-a",
        Address = Subnet,
        ExistingId = "/subscriptions/s/subnets/a",
        Choice = choice,
        Reason = reason
    };

    private IRenderedComponent<NextStepPanel> Panel(
        NextStepAction action, object? resource = null, bool redeploys = false, bool needsApproval = false, bool mayWrite = true)
    {
        if (mayWrite)
            Holding(PermissionNames.AutomationWorkflowsWrite);
        else
            Holding(PermissionNames.AutomationWorkflowsRead);

        var step = Stub.Of<INextStepAdviceFields>(new
        {
            Action = action,
            Effect = action == NextStepAction.None ? null : "What it does.",
            Reason = "Why it is so.",
            NeedsApproval = needsApproval,
            WorkflowId = redeploys ? null : (Guid?)Guid.CreateVersion7(),
            InstanceId = redeploys ? (Guid?)Guid.CreateVersion7() : null,
            Resources = resource is null
                ? Stub.ListFor<INextStepAdviceFields>(nameof(INextStepAdviceFields.Resources))
                : Stub.ListFor<INextStepAdviceFields>(nameof(INextStepAdviceFields.Resources), resource)
        });

        return Render<NextStepPanel>(parameters => parameters
            .Add(panel => panel.Step, step)
            .Add(panel => panel.OnAdopt, (string address) => _adopted.Add(address))
            .Add(panel => panel.OnReplace, (string address) => _replaced.Add(address))
            .Add(panel => panel.OnRedeploy, (IReadOnlyList<string> adopt) => _redeployed.Add(adopt))
            .Add(panel => panel.OnRetry, () => _retries++));
    }

    private static List<string> Buttons(IRenderedComponent<NextStepPanel> cut) =>
        [.. cut.FindAll("button").Select(button => button.TextContent.Trim())];

    // ── The step's own button ──

    [TestMethod]
    public void Redeploy_IsOffered_WithWhatItDoesAndWhy()
    {
        var cut = Panel(NextStepAction.Redeploy, redeploys: true);

        CollectionAssert.AreEqual(new[] { "Redeploy" }, Buttons(cut));
        Assert.Contains("Why it is so. What it does.", cut.Markup);
        Assert.Contains("asks nobody to approve it", cut.Markup);

        cut.Find("button").Click();

        Assert.IsEmpty(_redeployed.Single());
    }

    // Why: an earlier approval never counts for a new plan. Unsaid, a person would click and think the work is running
    // while it waits for somebody.
    [TestMethod]
    public void AStepPeopleMustApprove_SaysSoBeforeTheClick() =>
        Assert.Contains("people must approve that plan first", Panel(NextStepAction.Redeploy, redeploys: true, needsApproval: true).Markup);

    // Why: the details open from a chip that names the step. Without the button there, "Next step: retry" leads nowhere.
    [TestMethod]
    public void ARetry_IsOffered()
    {
        var cut = Panel(NextStepAction.Retry);

        CollectionAssert.AreEqual(new[] { "Retry" }, Buttons(cut));

        cut.Find("button").Click();

        Assert.AreEqual(1, _retries);
    }

    // Why: hidden, not disabled. A button the server refuses for this reader is a screen that lies (ADR017).
    [TestMethod]
    public void AReaderWhoMayNotWrite_SeesTheStep_AndNoButton()
    {
        var cut = Panel(NextStepAction.Redeploy, redeploys: true, mayWrite: false);

        Assert.IsEmpty(Buttons(cut));
        Assert.Contains("Why it is so.", cut.Markup);
    }

    [TestMethod]
    public void WhereNothingIsOffered_TheReasonIsShown_WithNoButton()
    {
        var cut = Panel(NextStepAction.None);

        Assert.IsEmpty(Buttons(cut));
        Assert.Contains("No next step", cut.Markup);
        Assert.Contains("Why it is so.", cut.Markup);
        Assert.DoesNotContain("approve", cut.Markup);
    }

    // ── What stands outside the state ──

    // Why: what the state lost is adopted in the run that puts the placement right. Run without it, the tool makes the
    // resource a second time, so that is the second choice, for a resource that was really deleted.
    [TestMethod]
    public void WhatADriftCheckFoundOutsideTheState_IsAdoptedByARedeploy()
    {
        var cut = Panel(NextStepAction.Adopt, Resource(AdoptionChoice.Adopt), redeploys: true);

        CollectionAssert.AreEqual(new[] { "Adopt", "Redeploy without adopting" }, Buttons(cut));

        cut.FindAll("button")[0].Click();
        cut.FindAll("button")[1].Click();

        CollectionAssert.AreEqual(new[] { Subnet }, _redeployed[0].ToList());
        Assert.IsEmpty(_redeployed[1]);
        Assert.IsEmpty(_adopted);
    }

    // Why: what an interrupted try was making is the instance's own, and importing it as it stands is the one safe
    // choice. A replace offered here would destroy a resource that works.
    [TestMethod]
    public void WhatAnInterruptedTryWasMaking_OffersAdopt_AndAdoptsItsAddress()
    {
        var cut = Panel(NextStepAction.Adopt, Resource(AdoptionChoice.Adopt));

        CollectionAssert.AreEqual(new[] { "Adopt" }, Buttons(cut));

        cut.Find("button").Click();

        CollectionAssert.AreEqual(new[] { Subnet }, _adopted);
    }

    // Why: the cloud may still remove what a failed create left, so a plain retry comes first; a replace destroys it,
    // and is offered after it, for when it still stands.
    [TestMethod]
    public void WhatAFailedCreateLeft_OffersRetryFirst_ThenReplace()
    {
        var cut = Panel(NextStepAction.Adopt, Resource(AdoptionChoice.RetryOrReplace));

        CollectionAssert.AreEqual(new[] { "Retry", "Replace" }, Buttons(cut));

        cut.FindAll("button")[1].Click();

        CollectionAssert.AreEqual(new[] { Subnet }, _replaced);
        Assert.AreEqual(0, _retries);
    }

    // Why: a resource Lembos did not make may be someone else's. No button may put it under the instance, whose
    // teardown would then destroy it; the reason says what to do before the retry.
    [TestMethod]
    public void WhatLembosDidNotMake_SaysWhy_AndIsNeitherAdoptedNorReplaced()
    {
        var cut = Panel(NextStepAction.Retry, Resource(AdoptionChoice.Neither, "Lembos did not make what stands at it."));

        CollectionAssert.AreEqual(new[] { "Retry" }, Buttons(cut));
        Assert.Contains("Lembos did not make what stands at it.", cut.Markup);
    }
}
