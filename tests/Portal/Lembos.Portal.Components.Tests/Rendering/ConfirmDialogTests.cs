using Bunit;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A deliberate yes to something with consequences, and an honest answer about whether it happened.
/// </summary>
/// <remarks>
/// The screen-that-lies case here is a form reporting success for a command the server refused (ADR017): the
/// dialog closes, the reader moves on, and the archive never happened.
/// </remarks>
[TestClass]
public class ConfirmDialogTests : PortalTestContext
{
    private IRenderedComponent<MudDialogProvider> _provider = null!;
    private IDialogReference _dialog = null!;

    private async Task Open(Func<Task<MutationOutcome>> onConfirm, string? consequence = "Its runs stop.")
    {
        Render<MudPopoverProvider>();
        _provider = Render<MudDialogProvider>();

        var dialogs = Services.GetRequiredService<IDialogService>();

        _dialog = await _provider.InvokeAsync(() => dialogs.ShowAsync<ConfirmDialog>("Archive checkout",
            new DialogParameters<ConfirmDialog>
            {
                { dialog => dialog.Message, "Archive checkout?" },
                { dialog => dialog.Consequence, consequence },
                { dialog => dialog.ConfirmLabel, "Archive" },
                { dialog => dialog.SuccessMessage, "Archived." },
                { dialog => dialog.OnConfirm, onConfirm }
            }));
    }

    private Task Confirm() => _provider.FindAll("button").Single(button => button.TextContent.Contains("Archive")).ClickAsync(new MouseEventArgs());

    // Why: the consequence is the reason the dialog exists. A dialog that only asks "are you sure?" tests
    // nothing except whether somebody can click twice.
    [TestMethod]
    public async Task TheConsequence_IsStated()
    {
        await Open(() => Task.FromResult(MutationOutcome.Ok));

        Assert.Contains("Its runs stop.", _provider.Markup);
    }

    [TestMethod]
    public async Task ASucceededCommand_ClosesTheDialog()
    {
        await Open(() => Task.FromResult(MutationOutcome.Ok));

        await Confirm();

        var result = await _dialog.Result;
        Assert.IsNotNull(result);
        Assert.IsFalse(result.Canceled);
    }

    [TestMethod]
    public async Task ARefusedCommand_StaysOpen_AndShowsTheServersMessage()
    {
        await Open(() => Task.FromResult(new MutationOutcome(false, "Archiving is refused while runs are active.")));

        await Confirm();

        Assert.Contains("Archiving is refused while runs are active.", _provider.Markup);
        Assert.IsFalse(_dialog.Result.IsCompleted);
    }

    // Why: an exception is still a no. Swallowed into a closed dialog it would read as a yes.
    [TestMethod]
    public async Task ACommandThatThrows_StaysOpen_AndSaysWhy()
    {
        await Open(() => throw new HttpRequestException("The Orchestrator could not be reached."));

        await Confirm();

        Assert.Contains("The Orchestrator could not be reached.", _provider.Markup);
        Assert.IsFalse(_dialog.Result.IsCompleted);
    }
}
