using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Delivery;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The sheet that takes a placement away: it asks for a teardown workflow of the workload instance, and says why.
/// </summary>
[TestClass]
public sealed class TeardownPlacementDialogTests : PortalTestContext
{
    private static readonly Guid InstanceId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000b1");

    private IRenderedComponent<MudDialogProvider> _dialogs = null!;
    private IDialogReference _sheet = null!;

    private async Task OpenAsync()
    {
        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();

        var dialogs = Services.GetRequiredService<IDialogService>();

        _sheet = await _dialogs.InvokeAsync(() => dialogs.ShowAsync<TeardownPlacementDialog>(
            "Tear down orders-db here?",
            new DialogParameters<TeardownPlacementDialog>
            {
                { sheet => sheet.InstanceId, InstanceId },
                { sheet => sheet.SubjectType, "resource" },
                { sheet => sheet.SubjectName, "checkout/orders-db" },
                { sheet => sheet.EnvironmentName, "northwind/prod" },
                { sheet => sheet.SlotName, "eu-west" }
            }));

        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("textarea")));
    }

    private async Task TearDownAsync(string reason)
    {
        await _dialogs.Find("textarea").InputAsync(new ChangeEventArgs { Value = reason });
        await _dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Tear down").ClickAsync(new MouseEventArgs());
    }

    // Why: the server finds the placement by its workload instance and keeps the reason on the workflow. Sent with
    // another id, it would tear down a placement nobody chose; sent untrimmed, the reason would carry the spaces typed.
    [TestMethod]
    public async Task TearingDown_SendsThePlacementAndTheTrimmedReason()
    {
        await OpenAsync();

        await TearDownAsync("  The orders moved to eu-north.  ");

        _dialogs.WaitForAssertion(() => Assert.HasCount(1, Sent.OfType<TearDownWorkloadInstanceInput>()));
        var sent = Sent.OfType<TearDownWorkloadInstanceInput>().Single();
        Assert.AreEqual(InstanceId, sent.Id);
        Assert.AreEqual("The orders moved to eu-north.", sent.Reason);

        var result = await _sheet.Result;
        Assert.IsNotNull(result);
        Assert.IsFalse(result.Canceled);
    }

    // Why: the server refuses a protected resource, or one a component depends on, with a message for the person. A
    // sheet that closed on it would read as a teardown that started.
    [TestMethod]
    public async Task ARefusedTeardown_ShowsTheServersMessage_AndTheSheetStaysOpen()
    {
        Refusals[typeof(ITearDownWorkloadInstanceResult)] = "checkout/orders-db is protected from deletion.";
        await OpenAsync();

        await TearDownAsync("The orders moved to eu-north.");

        _dialogs.WaitForAssertion(() => Assert.Contains("checkout/orders-db is protected from deletion.", _dialogs.Markup));
        Assert.IsFalse(_sheet.Result.IsCompleted);
    }

    // Why: a teardown no longer goes straight to the destroy. A sheet that said so would hide the grace, the policy and
    // the approval a person may then wait for.
    [TestMethod]
    public async Task ItSays_TheTeardownWaitsOutTheGrace_AndAsksDecommissionPolicy()
    {
        await OpenAsync();

        Assert.Contains("waits out any grace", _dialogs.Markup);
        Assert.Contains("decommission policy", _dialogs.Markup);
    }
}
