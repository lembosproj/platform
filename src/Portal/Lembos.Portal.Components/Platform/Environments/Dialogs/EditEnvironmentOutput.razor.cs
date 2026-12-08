using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Contract;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Platform.Environments.Dialogs;

public partial class EditEnvironmentOutput : EnvironmentDraftSheet
{
    [Parameter, EditorRequired] public string OutputName { get; set; } = string.Empty;

    /// <summary>
    /// The slot whose own value is open. Null for the version's value, which every slot publishes unless the slot has
    /// its own value.
    /// </summary>
    [Parameter] public string? SlotName { get; set; }

    private sealed record Stored(string Json, bool Sensitive);

    private IOutputDefinitionFields? _asked;
    private string? _draft;
    private bool _sensitive;
    private bool _prepared;

    /// <summary>
    /// What the blueprint version asks of this output. Null for an output that is declared but no longer asked for.
    /// </summary>
    private IOutputDefinitionFields? Asked => _asked;

    private IGetEnvironment_Environment_EffectiveVersion_Slots? Slot =>
        SlotName is { } name ? Version?.Slots.FirstOrDefault(slot => slot.Name == name) : null;

    private Stored? VersionValue =>
        Version?.DeclaredOutputs.FirstOrDefault(output => output.Name == OutputName) is { } declared
            ? new Stored(declared.Json, declared.Sensitive)
            : null;

    /// <summary>What this place declares itself: the version's value, or the slot's own value.</summary>
    private Stored? Here =>
        SlotName is null
            ? VersionValue
            : Slot?.OutputOverrides?.FirstOrDefault(output => output.Name == OutputName) is { } own
                ? new Stored(own.Json, own.Sensitive)
                : null;

    protected override async Task OnReadAsync(IGetEnvironment_Environment_Versions version)
    {
        var blueprintVersion = await BlueprintVersionAsync(version);
        _asked = (blueprintVersion is null ? [] : LevelContract.EveryOutput(blueprintVersion).Select(at => at.Output))
            .FirstOrDefault(output => output.Name == OutputName && output.Source is IDeclaredOutputFields);

        if (_prepared)
            return;

        // Read once — a re-read after a refusal leaves what the author is writing — and a slot's starts from the
        // version's, the value it departs from. A sensitive value is never shown back, only replaced.
        _prepared = true;
        var start = Here ?? VersionValue;
        _draft = start is { Sensitive: false } shown ? shown.Json : null;
        _sensitive = start?.Sensitive ?? false;
    }

    private Task SaveValue()
    {
        var output = new EnvironmentOutputInput { Name = OutputName, Json = _draft!.Trim(), Sensitive = _sensitive };

        return Send(SlotName is null
            ? async () => MutationOutcome.From(await Orchestrator.SetEnvironmentDraftOutput.ExecuteAsync(new SetEnvironmentDraftOutputInput
            {
                Id = EnvironmentId,
                VersionId = VersionId,
                Output = output,
                ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(EnvironmentId)
            }), data => data.SetEnvironmentDraftOutput)
            : () => SaveSlot([.. OverridesExcept(), output]));
    }

    private Task ClearValue() =>
        Send(SlotName is null
            ? async () => MutationOutcome.From(await Orchestrator.RemoveEnvironmentDraftOutput.ExecuteAsync(
                new RemoveEnvironmentDraftOutputInput
                {
                    Id = EnvironmentId,
                    VersionId = VersionId,
                    Name = OutputName,
                    ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(EnvironmentId)
                }), data => data.RemoveEnvironmentDraftOutput)
            : () => SaveSlot(OverridesExcept()));

    private async Task Send(Func<Task<MutationOutcome>> command)
    {
        await Act(command);

        if (Refusal is null)
            Dialog.Close(DialogResult.Ok(true));
    }

    private IReadOnlyList<EnvironmentOutputInput> OverridesExcept() =>
        [.. (Slot?.OutputOverrides ?? []).Where(output => output.Name != OutputName).Select(EnvironmentDraftInputs.Output)];

    /// <summary>
    /// A slot is saved whole, so its overrides are sent back with everything else that it holds, unchanged.
    /// </summary>
    private async Task<MutationOutcome> SaveSlot(IReadOnlyList<EnvironmentOutputInput> overrides) =>
        Slot is { } slot
            ? MutationOutcome.From(await Orchestrator.SetEnvironmentDraftSlot.ExecuteAsync(new SetEnvironmentDraftSlotInput
            {
                Id = EnvironmentId,
                VersionId = VersionId,
                Replacing = slot.Name,
                Slot = EnvironmentDraftInputs.Slot(slot, overrides: overrides),
                ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(EnvironmentId)
            }), data => data.SetEnvironmentDraftSlot)
            : new MutationOutcome(Succeeded: false, Message: $"This draft declares no slot '{SlotName}'.");
}
