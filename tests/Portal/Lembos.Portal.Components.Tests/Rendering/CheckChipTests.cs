using Bunit;
using Lembos.Core.Authorization;
using Lembos.Portal.Components.Shared;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A connection check as a chip: the answer at a glance, and the whole reading — with the way to ask again —
/// behind a click.
/// </summary>
[TestClass]
public class CheckChipTests : PortalTestContext
{
    private IRenderedComponent<MudPopoverProvider>? _popovers;

    private IRenderedComponent<CheckChip> Chip(bool pending = false, Func<Task<MutationOutcome>>? request = null) =>
        Render<CheckChip>(parameters => parameters
            .Add(chip => chip.Title, "Can it be fetched")
            .Add(chip => chip.Status, "Not found")
            .Add(chip => chip.Outcome, CheckOutcome.Failed)
            .Add(chip => chip.Message, "The tag no longer exists.")
            .Add(chip => chip.CheckedAt, DateTimeOffset.UtcNow.AddMinutes(-5))
            .Add(chip => chip.Pending, pending)
            .Add(chip => chip.Permission, PermissionNames.InfrastructureBlueprintsWrite)
            .Add(chip => chip.Request, request));

    // Why: a stale answer shown while a new check runs is the lie ConnectionCheck exists to avoid, and the chip
    // is now where most readers see the answer.
    [TestMethod]
    public void APendingCheck_SaysCheckingRatherThanTheLastAnswer()
    {
        _popovers ??= Render<MudPopoverProvider>();

        Assert.Contains("Checking…", Chip(pending: true).Markup);
        Assert.DoesNotContain("Checking…", Chip().Markup);
        Assert.Contains("Not found", Chip().Markup);
    }

    // Why: the chip carries only the answer; what the check said and the way to ask again must still be one click
    // away, or a failed check becomes a dead end.
    [TestMethod]
    public void Clicking_OpensTheReading_WithTheMessageAndCheckAgain()
    {
        Holding(PermissionNames.InfrastructureBlueprintsWrite);
        var asked = 0;
        var popovers = _popovers ??= Render<MudPopoverProvider>();

        var chip = Chip(request: () =>
        {
            asked++;
            return Task.FromResult(MutationOutcome.Ok);
        });

        chip.Find(".check-chip").Click();
        popovers.WaitForAssertion(() => Assert.Contains("The tag no longer exists.", popovers.Markup));

        popovers.FindAll("button").Single(button => button.TextContent.Contains("Check now")).Click();

        Assert.AreEqual(1, asked);
    }
}
