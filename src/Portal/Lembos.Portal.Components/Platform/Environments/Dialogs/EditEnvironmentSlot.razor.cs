using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Platform.Environments.Dialogs;

public partial class EditEnvironmentSlot : EnvironmentDraftSheet
{
    /// <summary>The slot that is open. Null for a slot being added.</summary>
    [Parameter] public string? SlotName { get; set; }

    private IReadOnlyList<IGetEnvironmentTargetChoices_ExecutionTargetsConnection_Nodes> _targets = [];
    private string _name = string.Empty;

    /// <summary>The dimensions as a JSON object of strings, as the map editor writes it.</summary>
    private string? _dimensions;

    private static readonly Shared.Schema.JsonSchemaNode TextSchema =
        Shared.Schema.JsonSchemaNode.Parse("""{"type":"string"}""");

    private List<OverrideRow> _overrides = [];
    private bool _prepared;

    /// <summary>A target the slot names, as the sheet edits it before it is saved.</summary>
    private sealed class OverrideRow
    {
        public Guid? TargetId { get; set; }
        public string? Alias { get; set; }
        public string? Region { get; set; }
    }

    private bool TakesRegion(OverrideRow row) =>
        _targets.FirstOrDefault(target => target.Id == row.TargetId) is { TakesRegion: true };

    private IGetEnvironment_Environment_EffectiveVersion_Slots? Stored =>
        SlotName is { } name ? Version?.Slots.FirstOrDefault(slot => slot.Name == name) : null;

    protected override async Task OnReadAsync(IGetEnvironment_Environment_Versions version)
    {
        if ((version.AllowsCrossTargetSlots || version.Slots.Any(slot => slot.Name == SlotName && slot.Targets is { Count: > 0 }))
            && _targets.Count == 0)
        {
            var choices = await Orchestrator.GetEnvironmentTargetChoices.ExecuteAsync();

            // Said where a slot's target is chosen, and left without the choice rather than offering none.
            if (choices.IsErrorResult())
                Refusal = choices.Errors[0].Message;
            else
                _targets = choices.Data?.ExecutionTargetsConnection?.Nodes ?? [];
        }

        if (_prepared)
            return;

        _prepared = true;

        if (version.Slots.FirstOrDefault(slot => slot.Name == SlotName) is { } slot)
        {
            _name = slot.Name;
            _dimensions = new System.Text.Json.Nodes.JsonObject(
                (slot.Dimensions ?? []).Select(dimension => KeyValuePair.Create(dimension.Key, (System.Text.Json.Nodes.JsonNode?)dimension.Value))).ToJsonString();
            _overrides = [.. (slot.Targets ?? []).Select(target => new OverrideRow
            {
                TargetId = target.TargetId,
                Alias = target.Alias,
                Region = target.Region
            })];
        }

    }

    private async Task SaveSlot()
    {
        var dimensions = (string.IsNullOrWhiteSpace(_dimensions) ? null : System.Text.Json.Nodes.JsonNode.Parse(_dimensions) as System.Text.Json.Nodes.JsonObject ?? [])
            ?.Where(pair => pair.Key.Length > 0)
            .Select(pair => new SlotDimensionInput { Key = pair.Key.Trim(), Value = pair.Value?.GetValue<string>() ?? string.Empty })
            .ToList() ?? [];

        // A slot is saved whole: what this sheet does not edit — its values, overrides and the slots it depends on — is
        // sent as stored. A new slot depends on none, so it goes with the first until the slot order says otherwise.
        var slot = Stored is { } stored
            ? EnvironmentDraftInputs.Slot(stored, _name.Trim(), dimensions)
            : new SlotDefinitionInput { Name = _name.Trim(), Dimensions = dimensions };

        slot.Targets =
        [
            .. _overrides.Where(row => row.TargetId is not null).Select(row => new TargetEntryInput
            {
                TargetId = row.TargetId!.Value,
                Alias = string.IsNullOrWhiteSpace(row.Alias) ? null : row.Alias.Trim(),
                Region = TakesRegion(row) && !string.IsNullOrWhiteSpace(row.Region) ? row.Region.Trim() : null
            })
        ];

        await Act(async () => MutationOutcome.From(await Orchestrator.SetEnvironmentDraftSlot.ExecuteAsync(new SetEnvironmentDraftSlotInput
        {
            Id = EnvironmentId,
            VersionId = VersionId,
            Replacing = SlotName,
            Slot = slot,
            ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(EnvironmentId)
        }), data => data.SetEnvironmentDraftSlot));

        if (Refusal is null)
            Dialog.Close(DialogResult.Ok(true));
    }

    /// <summary>
    /// Always asks for confirmation first, because the slot's values and overrides are removed with it.
    /// </summary>
    private async Task RemoveSlot()
    {
        var confirm = await Dialogs.ShowAsync<ConfirmDialog>($"Remove slot {SlotName}?", new DialogParameters<ConfirmDialog>
        {
            {
                sheet => sheet.Message,
                "What this slot supplies and publishes goes with it. A slot the version in force runs in must be drained before a version without it is published."
            },
            { sheet => sheet.ConfirmLabel, "Remove" },
            { sheet => sheet.ConfirmColor, Color.Error },
            {
                sheet => sheet.OnConfirm, async () => MutationOutcome.From(
                    await Orchestrator.RemoveEnvironmentDraftSlot.ExecuteAsync(
                        new RemoveEnvironmentDraftSlotInput
                        {
                            Id = EnvironmentId,
                            VersionId = VersionId,
                            Name = SlotName!,
                            ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(EnvironmentId)
                        }), data => data.RemoveEnvironmentDraftSlot)
            }
        });

        if (await confirm.Result is { Canceled: false })
            Dialog.Close(DialogResult.Ok(true));
    }
}
