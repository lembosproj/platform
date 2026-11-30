using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// What a failed run says to do about a resource its apply found standing outside the state: the server decides the
/// choice, and the panel offers that choice's buttons and no others (ADR012).
/// </summary>
[TestClass]
public class NextStepsPanelTests : PortalTestContext
{
    private const string Subnet = "module.this.azurerm_subnet.a";

    private readonly List<string> _adopted = [];
    private readonly List<string> _replaced = [];
    private int _retries;

    public NextStepsPanelTests() => Holding(PermissionNames.AutomationWorkflowsWrite);

    private static INextStepFields Step(AdoptionChoice choice, string? reason = null) =>
        Stub.Of<INextStepFields>(new
        {
            GroupKey = "slot-a",
            Address = Subnet,
            ExistingId = "/subscriptions/s/subnets/a",
            Choice = choice,
            Reason = reason
        });

    private IRenderedComponent<NextStepsPanel> Panel(INextStepFields step) =>
        Render<NextStepsPanel>(parameters => parameters
            .Add(panel => panel.Steps, [step])
            .Add(panel => panel.OnAdopt, (string address) => _adopted.Add(address))
            .Add(panel => panel.OnReplace, (string address) => _replaced.Add(address))
            .Add(panel => panel.OnRetry, () => _retries++));

    private static List<string> Buttons(IRenderedComponent<NextStepsPanel> cut) =>
        [.. cut.FindAll("button").Select(button => button.TextContent.Trim())];

    // Why: what an interrupted try was making is the instance's own, and importing it as it stands is the one safe
    // choice. A replace offered here would destroy a resource that works.
    [TestMethod]
    public void WhatAnInterruptedTryWasMaking_OffersAdopt_AndAdoptsItsAddress()
    {
        var cut = Panel(Step(AdoptionChoice.Adopt));

        CollectionAssert.AreEqual(new[] { "Adopt" }, Buttons(cut));

        cut.Find("button").Click();

        CollectionAssert.AreEqual(new[] { Subnet }, _adopted);
    }

    // Why: the cloud may still remove what a failed create left, so a plain retry comes first; a replace destroys it,
    // and is offered after it, for when it still stands.
    [TestMethod]
    public void WhatAFailedCreateLeft_OffersRetryFirst_ThenReplace()
    {
        var cut = Panel(Step(AdoptionChoice.RetryOrReplace));

        CollectionAssert.AreEqual(new[] { "Retry", "Replace" }, Buttons(cut));

        cut.FindAll("button")[1].Click();

        CollectionAssert.AreEqual(new[] { Subnet }, _replaced);
        Assert.AreEqual(0, _retries);
    }

    // Why: a resource Lembos did not make may be someone else's. No button may put it under the instance, whose
    // teardown would then destroy it; the reason says what to do instead.
    [TestMethod]
    public void WhatLembosDidNotMake_SaysWhy_AndOffersNoButton()
    {
        var cut = Panel(Step(AdoptionChoice.Neither, "Lembos did not make what stands at it."));

        Assert.IsEmpty(Buttons(cut));
        Assert.Contains("Lembos did not make what stands at it.", cut.Markup);
    }
}
