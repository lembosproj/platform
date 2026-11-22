using Bunit;
using Lembos.Portal.Components.Platform.Environments.Dialogs;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The question the environment's Actions menu asks before a slot's teardown sheet opens: which slot.</summary>
[TestClass]
public sealed class ChooseSlotDialogTests : PortalTestContext
{
    private IRenderedComponent<MudDialogProvider> _dialogs = null!;

    private AngleSharp.Dom.IElement Continue =>
        _dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Continue");

    // Why: the slot chosen is the one whose teardown sheet opens next. Continue before a choice, or a slot told other
    // than the one picked, would open the sheet for a slot nobody chose.
    [TestMethod]
    public async Task Continue_WaitsForASlot_AndTellsThePageTheOneChosen()
    {
        string? chosen = null;
        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();
        var dialogs = Services.GetRequiredService<IDialogService>();

        await _dialogs.InvokeAsync(() => dialogs.ShowAsync<ChooseSlotDialog>("Tear down which slot?",
            new DialogParameters<ChooseSlotDialog>
            {
                { sheet => sheet.Slots, (IReadOnlyList<string>)["eu-west", "eu-north"] },
                { sheet => sheet.OnChosen, (Action<string>)(slot => chosen = slot) }
            }));

        _dialogs.WaitForAssertion(() => Assert.HasCount(2, _dialogs.FindAll("input[type=radio]")));
        Assert.IsTrue(Continue.HasAttribute("disabled"));

        await _dialogs.FindAll("input[type=radio]")[1].ClickAsync(new MouseEventArgs());
        await Continue.ClickAsync(new MouseEventArgs());

        _dialogs.WaitForAssertion(() => Assert.AreEqual("eu-north", chosen));
    }
}
