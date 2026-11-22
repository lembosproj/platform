using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The sheet that proposes where a blueprint version's artifact lives, and has it checked.</summary>
[TestClass]
public sealed class EditDraftSourceTests : PortalTestContext
{
    private static readonly Guid BlueprintId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000e1");
    private static readonly Guid VersionId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000e2");

    // Why: the sheet stays open when the check refuses what was proposed, for the author to correct it. The proposal
    // and its check moved the blueprint's token, and the sheet kept expecting the one it opened with, so every
    // corrected "Check and save" was refused as somebody else's change until the sheet was reopened (found in the AKS
    // install test of 1.0.0-rc.1).
    [TestMethod]
    public async Task AfterItsOwnProposal_TheSheetNoLongerExpectsTheTokenItOpenedWith()
    {
        // Given
        Render<MudPopoverProvider>();
        var dialogs = Render<MudDialogProvider>();
        var edited = Services.GetRequiredService<EditedEntity>();
        using var opened = edited.Open(BlueprintId, concurrencyToken: 7);

        await dialogs.InvokeAsync(() => Services.GetRequiredService<IDialogService>().ShowAsync<EditDraftSource>(
            "1.0.0 · source",
            new DialogParameters
            {
                { "BlueprintId", BlueprintId },
                { "VersionId", VersionId }
            }));

        dialogs.WaitForAssertion(() => Assert.IsNotEmpty(dialogs.FindAll("button")));
        Type(dialogs, "Repository", "https://github.com/lembosproj/northwind");
        Type(dialogs, "Ref", "main");

        // When
        await dialogs.FindAll("button").Single(button => button.TextContent.Contains("Check and save", StringComparison.Ordinal))
            .ClickAsync(new MouseEventArgs());

        // Then
        dialogs.WaitForAssertion(() => Assert.HasCount(1, Sent.OfType<ProposeBlueprintDraftSourceInput>()));
        Assert.AreEqual(7L, Sent.OfType<ProposeBlueprintDraftSourceInput>().Single().ExpectedConcurrencyToken);
        Assert.IsNull(edited.ConcurrencyTokenOf(BlueprintId));
    }

    private static void Type(IRenderedComponent<MudDialogProvider> dialogs, string label, string text)
    {
        var id = dialogs.FindAll("label").Single(element => element.TextContent.Trim() == label).GetAttribute("for");
        dialogs.Find($"input#{id}").Input(text);
        dialogs.Find($"input#{id}").Blur();
    }
}
