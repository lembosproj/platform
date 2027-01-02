using Bunit;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The next step as a chip beside a status: its name at a glance, and the whole step, with its buttons, behind a click.
/// </summary>
[TestClass]
public class NextStepChipTests : PortalTestContext
{
    private readonly List<IReadOnlyList<string>> _redeployed = [];

    private IRenderedComponent<NextStepChip> Chip(NextStepAction action)
    {
        Holding(PermissionNames.AutomationWorkflowsWrite);

        var step = Stub.Of<INextStepAdviceFields>(new
        {
            Action = action,
            Effect = action == NextStepAction.None ? null : "What it does.",
            Reason = "Why it is so.",
            NeedsApproval = false,
            WorkflowId = (Guid?)null,
            InstanceId = (Guid?)Guid.CreateVersion7(),
            Resources = Stub.ListFor<INextStepAdviceFields>(nameof(INextStepAdviceFields.Resources))
        });

        return Render<NextStepChip>(parameters => parameters
            .Add(chip => chip.Step, step)
            .Add(chip => chip.OnRedeploy, (IReadOnlyList<string> adopt) => _redeployed.Add(adopt)));
    }

    // Why: the chip replaced a box that said everything. The reason and the button must still be one click away, or the
    // next step is only a label.
    [TestMethod]
    public void Clicking_OpensTheReasonAndTheButton()
    {
        var popovers = Render<MudPopoverProvider>();
        var chip = Chip(NextStepAction.Redeploy);

        Assert.DoesNotContain("Why it is so.", popovers.Markup);

        chip.MenuNamed("Next step: redeploy. Show details").Click();
        popovers.WaitForAssertion(() => Assert.Contains("Why it is so. What it does.", popovers.Markup));

        popovers.FindAll("button").Single(button => button.TextContent.Contains("Redeploy")).Click();

        Assert.IsEmpty(_redeployed.Single());
        popovers.WaitForAssertion(() => Assert.DoesNotContain("Why it is so.", popovers.Markup));
    }

    // Why: the glow asks the reader to act. Where nothing is offered there is nothing to act on, and the reason is still
    // one click away.
    [TestMethod]
    public void OnlyAStepThatIsOffered_Glows()
    {
        var popovers = Render<MudPopoverProvider>();

        Assert.HasCount(1, Chip(NextStepAction.Redeploy).FindAll(".next-step-chip-offered"));

        var none = Chip(NextStepAction.None);
        Assert.IsEmpty(none.FindAll(".next-step-chip-offered"));

        none.MenuNamed("No next step. Show details").Click();
        popovers.WaitForAssertion(() => Assert.Contains("Why it is so.", popovers.Markup));
    }
}
