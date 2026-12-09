using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Workflows;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>
/// A draft version's preview beside the apply that published it, level by level, opened from either one's details.
/// </summary>
[TestClass]
public sealed class PreviewComparisonDialogTests : PortalTestContext
{
    private static readonly Guid PreviewId = Guid.CreateVersion7();
    private static readonly Guid UpdateId = Guid.CreateVersion7();

    private IRenderedComponent<MudDialogProvider> _dialogs = null!;
    private IDialogReference _sheet = null!;

    /// <summary>
    /// The foundation, which neither named its changes for, and agrees by its counts; and a slot whose apply deletes a
    /// role the preview never showed.
    /// </summary>
    private static IPreviewComparisonFields Comparison() =>
        Stub.Of<IPreviewComparisonFields>(new
        {
            PreviewId,
            UpdateId,
            Matches = (bool?)false,
            Levels = Stub.ListFor<IPreviewComparisonFields>(nameof(IPreviewComparisonFields.Levels),
                new
                {
                    InstanceType = InstanceType.Foundation,
                    SlotName = (string?)null,
                    Matches = (bool?)true,
                    ByResource = false,
                    Preview = Counts(Previewed, 0, 1, 0),
                    Update = Counts(Updated, 0, 1, 0),
                    Differences = Stub.ListFor<ILevelComparisonFields>(nameof(ILevelComparisonFields.Differences))
                },
                new
                {
                    InstanceType = InstanceType.Slot,
                    SlotName = (string?)"eu-west",
                    Matches = (bool?)false,
                    ByResource = true,
                    Preview = Counts(Previewed, 1, 0, 0),
                    Update = Counts(Updated, 1, 0, 1),
                    Differences = Stub.ListFor<ILevelComparisonFields>(nameof(ILevelComparisonFields.Differences),
                        new { Address = "aws_iam_role.legacy", Preview = (ChangeAction?)null, Update = (ChangeAction?)ChangeAction.Delete })
                })
        });

    private const string Previewed = nameof(ILevelComparisonFields.Preview);
    private const string Updated = nameof(ILevelComparisonFields.Update);

    /// <summary>What one side planned at a level, as the property it answers is typed.</summary>
    private static object Counts(string side, int add, int change, int destroy) =>
        Stub.For<ILevelComparisonFields>(side, new { Add = add, Change = change, Destroy = destroy, IsComplete = true });

    private async Task OpenAsync()
    {
        Render<MudPopoverProvider>();
        _dialogs = Render<MudDialogProvider>();

        var dialogs = Services.GetRequiredService<IDialogService>();
        _sheet = await _dialogs.InvokeAsync(() => dialogs.ShowAsync<PreviewComparisonDialog>(
            "The preview beside its apply",
            new DialogParameters<PreviewComparisonDialog>
            {
                { d => d.Comparison, Comparison() },
                { d => d.ShownId, UpdateId }
            }));

        _dialogs.WaitForAssertion(() => Assert.Contains("Slot eu-west", _dialogs.Markup));
    }

    // Why: the reason to compare is to see what the apply does that the preview never showed. Counts alone would say
    // "+1 -1" and hide that the extra change is a role being deleted.
    [TestMethod]
    public async Task ALevelThatDiffers_ListsEachResource_WithWhatEachSideDoesToIt()
    {
        await OpenAsync();

        var slot = _dialogs.FindAll(".cmp-level").Single(level => level.TextContent.Contains("Slot eu-west"));
        Assert.Contains("differs", slot.QuerySelector(".cmp-verdict")!.TextContent);
        var row = slot.QuerySelector("tbody tr")!;
        Assert.Contains("aws_iam_role.legacy", row.TextContent);
        Assert.Contains("no change", row.TextContent);
        Assert.Contains("delete", row.QuerySelector(".cmp-change-destroy")!.TextContent);
    }

    // Why: counts that agree say less than resources that agree. A level compared only by its counts says so, so a reader
    // does not take "same" for more than it is.
    [TestMethod]
    public async Task ALevelComparedByCountsOnly_SaysSo()
    {
        await OpenAsync();

        var foundation = _dialogs.FindAll(".cmp-level").Single(level => level.TextContent.Contains("Foundation"));
        Assert.Contains("same counts", foundation.QuerySelector(".cmp-verdict")!.TextContent);
        Assert.Contains("Compared by their counts only", foundation.TextContent);
        Assert.IsEmpty(foundation.QuerySelectorAll("tbody tr"));
    }

    // Why: the sheet is opened from one side's details. Opening that side again would close the sheet onto the same page;
    // the other side is the one to go to.
    [TestMethod]
    public async Task TheOtherSide_OpensFromIt_AndTheSideShownDoesNot()
    {
        await OpenAsync();

        var update = _dialogs.FindAll("button").Single(button => button.TextContent.Contains("Open the apply"));
        Assert.IsTrue(update.HasAttribute("disabled"));

        await _dialogs.FindAll("button").Single(button => button.TextContent.Contains("Open the preview")).ClickAsync(new());

        var result = await _sheet.Result;
        Assert.AreEqual(PreviewId, result!.Data);
    }
}
