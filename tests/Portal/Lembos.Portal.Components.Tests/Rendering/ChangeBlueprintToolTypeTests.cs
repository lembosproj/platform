using Bunit;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Platform.Blueprints.Dialogs;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Lembos.Portal.Components.Tests.Rendering;

/// <summary>The sheet that changes the tool a blueprint is expected to be applied with.</summary>
[TestClass]
public sealed class ChangeBlueprintToolTypeTests : PortalTestContext
{
    private static readonly Guid BlueprintId = Guid.Parse("0198a0e4-0000-7000-8000-0000000000d1");

    // Why: the blueprint page opens the sheet with the client's enum, through untyped dialog parameters that the
    // compiler cannot check. A parameter typed as a string made Blazor fail to set it, and that failure ended the
    // page's circuit: opening "Change tool" broke the Portal until a reload.
    [TestMethod]
    public async Task OpenedWithTheBlueprintsTool_ItIsChosen_AndConfirmingSendsIt()
    {
        // Given
        Render<MudPopoverProvider>();
        var dialogs = Render<MudDialogProvider>();
        var service = Services.GetRequiredService<IDialogService>();

        // When
        await dialogs.InvokeAsync(() => service.ShowAsync<ChangeBlueprintToolType>(
            "Change tool",
            new DialogParameters
            {
                { nameof(ChangeBlueprintToolType.Id), BlueprintId },
                { nameof(ChangeBlueprintToolType.CurrentTool), BlueprintToolType.Helm }
            }));

        dialogs.WaitForAssertion(() => Assert.IsNotEmpty(dialogs.FindAll("button")));
        await dialogs.FindAll("button").Single(button => button.TextContent.Trim() == "Change tool")
            .ClickAsync(new MouseEventArgs());

        // Then
        dialogs.WaitForAssertion(() => Assert.HasCount(1, Sent.OfType<ChangeBlueprintToolTypeInput>()));
        var sent = Sent.OfType<ChangeBlueprintToolTypeInput>().Single();
        Assert.AreEqual(BlueprintId, sent.Id);
        Assert.AreEqual("Helm", sent.ToolType);
    }
}
