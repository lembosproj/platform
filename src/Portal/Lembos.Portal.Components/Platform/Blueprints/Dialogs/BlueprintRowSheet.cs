using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

/// <summary>
/// What every one-row sheet of a blueprint draft does in the same way. Each sheet edits one input, output, dimension,
/// fallback or generated target, and is opened from its row (ADR017). The sheet reads the draft's contract and sends
/// one command. It closes once the server accepts the command, and it shows a refusal in the server's words. Removing a
/// row asks first.
/// </summary>
public abstract class BlueprintRowSheet : ComponentBase
{
    [Inject] protected IOrchestratorClient Orchestrator { get; set; } = null!;

    /// <summary>The version the sheet was opened on, which its command expects (ADR008).</summary>
    [Inject] protected EditedEntity Edited { get; set; } = null!;

    [Inject] protected IDialogService Dialogs { get; set; } = null!;

    [CascadingParameter] protected IMudDialogInstance Dialog { get; set; } = null!;

    [Parameter, EditorRequired] public Guid BlueprintId { get; set; }

    [Parameter, EditorRequired] public Guid VersionId { get; set; }

    /// <summary>
    /// The level of an environment blueprint version: <c>Foundation</c> or <c>Slot</c>. It is null for a workload
    /// blueprint version.
    /// </summary>
    [Parameter] public string? Level { get; set; }

    protected IGetBlueprintVersionContract_BlueprintByVersion_Versions? Version { get; private set; }

    protected bool Loaded { get; private set; }

    protected bool Busy { get; private set; }

    protected string? Refusal { get; set; }

    protected override async Task OnInitializedAsync()
    {
        var result = await Orchestrator.GetBlueprintVersionContract.ExecuteAsync(VersionId);

        if (result.IsErrorResult())
        {
            Refusal = result.Errors[0].Message;
            return;
        }

        Version = result.Data?.BlueprintByVersion?.Versions.FirstOrDefault(candidate => candidate.Id == VersionId);
        await OnReadAsync();
        Loaded = true;
    }

    /// <summary>What the sheet reads besides the contract, and fills its fields from. It runs once.</summary>
    protected virtual Task OnReadAsync() => Task.CompletedTask;

    /// <summary>
    /// Sends one command. The sheet closes once the server accepts it. When the server refuses it, the sheet stays open
    /// and shows the refusal.
    /// </summary>
    protected async Task Act(Func<Task<MutationOutcome>> command)
    {
        Busy = true;
        Refusal = null;

        try
        {
            var outcome = await command();

            if (!outcome.Succeeded)
            {
                Refusal = outcome.Message;
                return;
            }

            Dialog.Close(DialogResult.Ok(true));
        }
        catch (Exception error)
        {
            Refusal = error.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>Removes the row after the user says yes. The message says what else goes when the row goes.</summary>
    protected async Task ConfirmRemove(string title, string message, Func<Task<MutationOutcome>> command)
    {
        var confirm = await Dialogs.ShowAsync<ConfirmDialog>(title, new DialogParameters<ConfirmDialog>
        {
            { sheet => sheet.Message, message },
            { sheet => sheet.ConfirmLabel, "Remove" },
            { sheet => sheet.ConfirmColor, Color.Error },
            { sheet => sheet.OnConfirm, command }
        });

        if (await confirm.Result is { Canceled: false })
            Dialog.Close(DialogResult.Ok(true));
    }

    protected void Cancel() => Dialog.Cancel();

    protected static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
