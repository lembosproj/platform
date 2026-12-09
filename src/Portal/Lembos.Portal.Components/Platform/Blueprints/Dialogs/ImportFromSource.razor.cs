using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

public partial class ImportFromSource : LembosComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public Guid BlueprintId { get; set; }

    [Parameter, EditorRequired] public Guid VersionId { get; set; }

    /// <summary>
    /// The level of an environment blueprint version: <c>Foundation</c> or <c>Slot</c>. It is null for a workload
    /// blueprint version.
    /// </summary>
    [Parameter] public string? Level { get; set; }

    [Parameter] public bool Disabled { get; set; }

    /// <summary>Raised once an import has finished, so that the page reads its rows again.</summary>
    [Parameter] public EventCallback OnImported { get; set; }

    private bool _waiting;

    /// <summary>When a page is opened again while its import is waiting, it goes on waiting for the import.</summary>
    protected override async Task OnInitializedAsync()
    {
        // Before the read, so a reading that lands during it is heard.
        Follow(VersionId);

        if (await ReadAsync() is { ImportPending: true } standing && Asks(standing))
            _waiting = true;
    }

    /// <remarks>
    /// The component follows the wait instead of asking again on a timer, because a reading of the source is announced
    /// on its version when it finishes (ADR013). It follows again each time the parameters are set, so a button that
    /// the page reuses for another version follows that version.
    /// </remarks>
    protected override void OnParametersSet() => Follow(VersionId);

    protected override Task OnActivitySettledAsync() => _waiting ? Settle() : Task.CompletedTask;

    private async Task Confirm()
    {
        Func<Task<MutationOutcome>> import = Ask;

        var confirm = await Dialogs.ShowAsync<ConfirmDialog>("Import the inputs and outputs from source", new DialogParameters<ConfirmDialog>
        {
            { sheet => sheet.Message, Replaces },
            { sheet => sheet.ConfirmLabel, "Import" },
            { sheet => sheet.ConfirmColor, Color.Primary },
            { sheet => sheet.OnConfirm, import }
        });

        if (await confirm.Result is not { Canceled: false })
            return;

        _waiting = true;
    }

    private const string Replaces =
        "The source is read again and the inputs and outputs become exactly what it declares: new ones are added, ones " +
        "it no longer declares are removed, and kept ones take its type, and an input its default. Who provides each " +
        "input is kept where it still has it, and new ones start with the spec. Outputs read from elsewhere are left alone.";

    private async Task<MutationOutcome> Ask() =>
        MutationOutcome.From(await Orchestrator.ImportBlueprintDraftInterface.ExecuteAsync(new ImportBlueprintDraftInterfaceInput
        {
            Id = BlueprintId,
            VersionId = VersionId,
            Level = Level,
            Inputs = true,
            Outputs = true
        }), data => data.ImportBlueprintDraftInterface);

    private async Task Settle()
    {
        if (await ReadAsync() is not { } standing || (standing.ImportPending && Asks(standing)))
            return;

        _waiting = false;
        Report(standing.LastImportMessage, standing.LastImportSucceeded);

        if (standing.LastImportSucceeded)
            await OnImported.InvokeAsync();
    }

    private static bool Asks(IGetSourceInterface_SourceInterface standing) =>
        standing.ImportsInputs || standing.ImportsOutputs;

    private async Task<IGetSourceInterface_SourceInterface?> ReadAsync()
    {
        var result = await Orchestrator.GetSourceInterface.ExecuteAsync(VersionId, Level, ComponentCancellationToken);

        if (result.IsErrorResult())
        {
            Report(result.Errors[0].Message, succeeded: false);
            return null;
        }

        return result.Data?.SourceInterface;
    }

    private void Report(string? message, bool succeeded)
    {
        if (message is { Length: > 0 })
            Snackbar.Add(message, succeeded ? Severity.Success : Severity.Warning);
    }
}
