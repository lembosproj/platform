using Bunit;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Dialogs;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// The page mechanics that used to be fifteen copies and are now one: opening a dialog, confirming, the lifecycle
/// actions, and the guard on acting at all.
/// </summary>
[TestClass]
public class DetailPageHelpersTests : PortalTestContext
{
    private readonly Probe<ProbeEntity> _probe = new() { Answer = _ => (null, new ProbeEntity("Maintainer")) };

    private IRenderedComponent<MudDialogProvider> _dialogs = null!;

    private IRenderedComponent<ProbeDetailPage> Open(string name = "Maintainer")
    {
        _probe.Answer = _ => (null, new ProbeEntity(name));
        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();

        Navigation.NavigateTo("organization/roles/0198a0e4-0000-7000-8000-000000000001");
        var cut = Render<ProbeDetailPage>(parameters => parameters
            .Add(page => page.Probe, _probe)
            .Add(page => page.Id, Guid.Parse("0198a0e4-0000-7000-8000-000000000001")));

        cut.WaitForAssertion(() => Assert.AreEqual(name, cut.Find("h1").TextContent));
        return cut;
    }

    // Why: the whole entity is refetched after a change, because a rename changes the breadcrumb and a move the
    // map — and a cancelled dialog changed nothing, so it must not cost a request.
    [TestMethod]
    public async Task ADialogThatSaves_RefetchesTheEntity_AndOneThatIsCancelled_DoesNot()
    {
        var cut = Open();
        var before = _probe.Requests.Count;

        var shown = cut.InvokeAsync(() => cut.Instance.Show<EditDescriptionDialog>("Describe Maintainer",
            new DialogParameters<EditDescriptionDialog>
            {
                { dialog => dialog.Save, _ => Task.FromResult(MutationOutcome.Ok) }
            }));
        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("button")));
        await _dialogs.FindAll("button").Single(button => button.TextContent.Contains("Save")).ClickAsync(new MouseEventArgs());
        await shown;

        Assert.HasCount(before + 1, _probe.Requests);

        var cancelled = cut.InvokeAsync(() => cut.Instance.Show<EditDescriptionDialog>("Describe Maintainer",
            new DialogParameters<EditDescriptionDialog>
            {
                { dialog => dialog.Save, _ => Task.FromResult(MutationOutcome.Ok) }
            }));
        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("button")));
        await _dialogs.FindAll("button").Single(button => button.TextContent.Contains("Cancel")).ClickAsync(new MouseEventArgs());
        await cancelled;

        Assert.HasCount(before + 1, _probe.Requests);
    }

    // Why: read again through the page's loading state, everything under it remounted after each save, and a long
    // version's pane went back to its top whenever one of its rows was saved from a sheet.
    [TestMethod]
    public async Task ADialogThatSaves_ReadsTheEntityAgain_WithoutTheLoadingState()
    {
        var cut = Open();
        var hold = new TaskCompletionSource();
        _probe.Hold = hold;
        _probe.Answer = _ => (null, new ProbeEntity("Renamed"));

        var shown = Describe(cut);
        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("button")));
        await _dialogs.FindAll("button").Single(button => button.TextContent.Contains("Save")).ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.HasCount(2, _probe.Requests));
        Assert.AreEqual("Maintainer", cut.Find("h1").TextContent);
        Assert.IsEmpty(cut.FindAll("[role=status]"));

        hold.SetResult();
        await shown;
        cut.WaitForAssertion(() => Assert.AreEqual("Renamed", cut.Find("h1").TextContent));
    }

    // Why: a sheet that took the entity away leaves nothing to read quietly; kept on screen, it would still offer acts on
    // something gone. The page says it is gone instead.
    [TestMethod]
    public async Task ADialogThatSaves_WhereTheEntityIsGone_ShowsItsNotFoundState()
    {
        var cut = Open();
        _probe.Answer = _ => (null, null);

        var shown = Describe(cut);
        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("button")));
        await _dialogs.FindAll("button").Single(button => button.TextContent.Contains("Save")).ClickAsync(new MouseEventArgs());
        await shown;

        cut.WaitForAssertion(() => Assert.Contains("No such probe", cut.Markup));
    }

    private static Task Describe(IRenderedComponent<ProbeDetailPage> cut) =>
        cut.InvokeAsync(() => cut.Instance.Show<EditDescriptionDialog>("Describe Maintainer",
            new DialogParameters<EditDescriptionDialog>
            {
                { dialog => dialog.Save, _ => Task.FromResult(MutationOutcome.Ok) }
            }));

    [TestMethod]
    public void AConfirmation_StatesItsConsequence()
    {
        var cut = Open();

        _ = cut.InvokeAsync(() => cut.Instance.Confirm("Its owners stop reaching it.", () => Task.FromResult(MutationOutcome.Ok)));

        _dialogs.WaitForAssertion(() => Assert.Contains("Its owners stop reaching it.", _dialogs.Markup));
        Assert.Contains("Archive Maintainer?", _dialogs.Markup);
    }

    // Why: a description cleared to nothing removes it. Saved as an empty string it would be a description of
    // nothing, shown as a blank line under the name.
    [TestMethod]
    public async Task ADescriptionClearedToNothing_IsSavedAsNone()
    {
        var cut = Open();
        string? saved = "unset";

        var shown = cut.InvokeAsync(() => cut.Instance.Show<EditDescriptionDialog>("Describe Maintainer",
            new DialogParameters<EditDescriptionDialog>
            {
                { dialog => dialog.CurrentDescription, "Writes things" },
                {
                    dialog => dialog.Save, description =>
                    {
                        saved = description;
                        return Task.FromResult(MutationOutcome.Ok);
                    }
                }
            }));
        _dialogs.WaitForAssertion(() => Assert.IsNotEmpty(_dialogs.FindAll("textarea")));
        await _dialogs.Find("textarea").ChangeAsync(new ChangeEventArgs { Value = "   " });
        await _dialogs.FindAll("button").Single(button => button.TextContent.Contains("Save")).ClickAsync(new MouseEventArgs());
        await shown;

        Assert.IsNull(saved);
    }

    // Why: an archived entity is never also archivable. A menu offering both offers one the server refuses.
    [TestMethod]
    public void ArchiveOrRestore_OffersOnlyTheOneThatApplies()
    {
        var cut = Open();

        Assert.AreEqual("Archive", cut.Instance.ArchiveOrRestoreFor(archived: false).Label);
        Assert.AreEqual("Restore", cut.Instance.ArchiveOrRestoreFor(archived: true).Label);
        Assert.IsTrue(cut.Instance.ArchiveOrRestoreFor(archived: true).Destructive);
    }

    // Why: dialog keys are addresses, so a hand-typed ?dialog=rename reaches an entity whose menu offered nothing.
    // A page that says the entity takes no commands must not open a form whose every outcome is a refusal.
    [TestMethod]
    public async Task AnEntityThePageWillNotActOn_OpensNothing()
    {
        var acted = 0;
        var cut = Open("Built-in");

        await cut.InvokeAsync(() => cut.Instance.Act(_ => { acted++; return Task.CompletedTask; }));

        Assert.AreEqual(0, acted);
    }

    [TestMethod]
    public async Task AnEntityThePageActsOn_Opens()
    {
        var acted = 0;
        var cut = Open("Maintainer");

        await cut.InvokeAsync(() => cut.Instance.Act(_ => { acted++; return Task.CompletedTask; }));

        Assert.AreEqual(1, acted);
    }
}
