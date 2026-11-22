using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Platform.Environments.Dialogs;

/// <summary>
/// What every list sheet of an environment draft does in the same way. It reads the draft. It sends one command per
/// action and reads the draft again after it, so what is on screen is what the server stored, and a refusal is shown
/// in the server's words. It closes with Done and tells the page whether anything changed. The sheets differ only in
/// their rows.
/// </summary>
public abstract class EnvironmentDraftSheet : ComponentBase
{
    [Inject] protected IOrchestratorClient Orchestrator { get; set; } = null!;

    /// <summary>
    /// The version that the sheet was opened on. Its commands expect this version until one of them succeeds (ADR008).
    /// </summary>
    [Inject] protected EditedEntity Edited { get; set; } = null!;

    [CascadingParameter] protected IMudDialogInstance Dialog { get; set; } = null!;

    [Parameter, EditorRequired] public Guid EnvironmentId { get; set; }

    [Parameter, EditorRequired] public Guid VersionId { get; set; }

    /// <summary>The draft as last read.</summary>
    protected IGetEnvironment_Environment_Versions? Version { get; private set; }

    protected bool Loaded { get; private set; }

    protected bool Busy { get; private set; }

    /// <summary>Why the last command was refused, in the server's words.</summary>
    protected string? Refusal { get; set; }

    /// <summary>
    /// Why the draft could not be read: the server's message, or a note that the draft is gone. The sheet shows it with
    /// a retry in place of its rows, never as an empty list (ADR017).
    /// </summary>
    protected string? ReadProblem { get; private set; }

    private bool _changed;

    protected override Task OnInitializedAsync() => ReloadAsync();

    /// <summary>Reads the draft again, then whatever else the sheet's rows are read from.</summary>
    protected async Task ReloadAsync()
    {
        ReadProblem = null;
        var result = await Orchestrator.GetEnvironment.ExecuteAsync(EnvironmentId);

        if (result.IsErrorResult())
        {
            ReadProblem = result.Errors[0].Message;
            return;
        }

        Version = result.Data?.Environment?.Versions.FirstOrDefault(version => version.Id == VersionId);

        if (Version is null)
        {
            ReadProblem = "This draft is no longer here — it was published or discarded meanwhile.";
            return;
        }

        await OnReadAsync(Version);
        Loaded = true;
    }

    /// <summary>What a sheet reads beside the draft — the blueprint version its rows come from.</summary>
    protected virtual Task OnReadAsync(IGetEnvironment_Environment_Versions version) => Task.CompletedTask;

    /// <summary>Closes the row that is open for editing, once the server has accepted it.</summary>
    protected virtual void CloseEditor() { }

    /// <summary>Sends one command, then reads the draft as the server now holds it.</summary>
    protected async Task Act(Func<Task<MutationOutcome>> command, bool closesEditor = false)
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

            if (closesEditor)
                CloseEditor();

            // Open still, so the next command must not expect the version this one moved past.
            Edited.Saved(EnvironmentId);
            _changed = true;
            await ReloadAsync();
        }
        finally
        {
            Busy = false;
        }
    }

    protected void Done()
    {
        if (_changed)
            Dialog.Close(DialogResult.Ok(true));
        else
            Dialog.Cancel();
    }

    /// <summary>
    /// The blueprint version that the draft is built from, as the contract sheets read it. Null where it cannot be
    /// read.
    /// </summary>
    protected async Task<IBlueprintVersionContract?> BlueprintVersionAsync(IGetEnvironment_Environment_Versions version)
    {
        var id = version.BlueprintVersionId;
        var result = await Orchestrator.GetBlueprintVersionContract.ExecuteAsync(id);

        if (result.IsErrorResult())
        {
            ReadProblem = result.Errors[0].Message;
            return null;
        }

        return result.Data?.BlueprintByVersion?.Versions.FirstOrDefault(candidate => candidate.Id == id);
    }
}
