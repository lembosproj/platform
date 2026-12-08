using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Schema;
using Lembos.Portal.Components.Shared.Values;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Platform.Environments.Dialogs;

public partial class EditEnvironmentInput : EnvironmentDraftSheet
{
    [Parameter, EditorRequired] public string InputName { get; set; } = string.Empty;

    /// <summary>
    /// Whether the input belongs to the slot level, so one slot answers it, rather than to the version for every slot.
    /// </summary>
    [Parameter] public bool SlotLevel { get; set; }

    [Parameter] public string? SlotName { get; set; }

    private IInputDefinitionFields? _input;
    private readonly Dictionary<string, Answer> _props = new(StringComparer.Ordinal);
    private List<ListItem> _items = [];
    private List<MapEntry> _entries = [];
    private Answer _whole = new();
    private bool _prepared;

    /// <summary>
    /// Whether a secret answers an object or a map whole, rather than the author writing it one part at a time.
    /// </summary>
    private bool _secretWhole;

    private IInputDefinitionFields? Input => _input;

    private IGetEnvironment_Environment_EffectiveVersion_Slots? Slot =>
        SlotName is { } name ? Version?.Slots.FirstOrDefault(slot => slot.Name == name) : null;

    /// <summary>What the level holds now — the version's values, or the slot's.</summary>
    private IReadOnlyList<IInputValueFields> Values => SlotLevel ? Slot?.InputValues ?? [] : Version?.InputValues ?? [];

    /// <summary>
    /// The input's type, cut down to the places that the environment provides. This is what this side may write.
    /// </summary>
    private JsonSchemaNode? Side => Input is { } input
        ? JsonSchemaNode.Parse(SideSchema.For(input.CheckedTypeSchema, [.. input.Bindings.Select(binding => (binding.Path, binding.Provider))], "Environment"))
        : null;

    private JsonSchemaNode? Whole => Input is { } input ? JsonSchemaNode.Parse(input.CheckedTypeSchema) : null;

    private bool IsObject => Side is { Type: JsonSchemaType.Object, Properties.Count: > 0 };

    private IReadOnlySet<string> EditableMembers => Side?.Properties.Select(member => member.Key).ToHashSet(StringComparer.Ordinal) ?? [];

    private JsonSchemaNode? ItemSchema => Side is { Type: JsonSchemaType.Array, Items: { } items } ? items : null;

    private JsonSchemaNode? EntrySchema => Side is { Type: JsonSchemaType.Map } map ? map.Items ?? JsonSchemaNode.Parse(null) : null;

    private IReadOnlyList<ContractRow> Tree => Input is { } input ? ContractTree.Of(input) : [];

    private static bool IsUnder(string name, string path) =>
        name == path || name.StartsWith(path + ".", StringComparison.Ordinal) || name.StartsWith(path + "[", StringComparison.Ordinal);

    private bool AnySupplied => Values.Any(value => IsUnder(value.Name, InputName));

    protected override async Task OnReadAsync(IGetEnvironment_Environment_Versions version)
    {
        var blueprintVersion = await BlueprintVersionAsync(version);
        var level = SlotLevel ? EnvironmentLevels.Slot : EnvironmentLevels.Foundation;

        _input = (blueprintVersion is null ? [] : LevelContract.InputsAt(blueprintVersion, level))
            .FirstOrDefault(input => input.Name == InputName && input.Providers.Contains("Environment"));

        if (_prepared || _input is null)
            return;

        // Read once: a re-read after a refusal leaves what the author is writing.
        _prepared = true;
        IReadOnlyList<IInputValueFields> values = SlotLevel
            ? [.. version.Slots.FirstOrDefault(slot => slot.Name == SlotName)?.InputValues ?? []]
            : [.. version.InputValues];
        var own = values.FirstOrDefault(value => value.Name == InputName);

        if ((IsObject || EntrySchema is not null) && own?.Expression is ISecretExpressionFields)
        {
            _secretWhole = true;
            _whole = Answer.Of(own);
        }

        if (IsObject)
        {
            foreach (var name in EditableMembers)
            {
                _props[name] = values.FirstOrDefault(value => value.Name == $"{InputName}.{name}") is { } member
                    ? Answer.Of(member)
                    : Answer.Parse(own.LiteralJson()) is JsonObject fields && fields[name] is { } part
                        ? Answer.OfJson(part)
                        : new Answer();
            }
        }
        else if (ItemSchema is { } itemSchema)
        {
            _items = own is null ? [] : ListItem.Read(values, InputName, itemSchema);
        }
        else if (EntrySchema is not null)
        {
            _entries = MapEntry.Read(values, InputName, EntrySchema);
        }
        else
        {
            _whole = Answer.Of(own);
        }
    }

    /// <summary>What the blueprint leaves in place at a path: its answer, or else the type's default.</summary>
    private Standing BlueprintAt(string path) =>
        Tree.FirstOrDefault(row => row.Path == path) is { } row && ValueSource.Standing(row) is { } standing
            ? new Standing(standing.Json, Answer.Parse(standing.Json) is JsonArray list ? $"{list.Count} items" : null, standing.Source)
            : Standing.Nothing;

    /// <summary>What an item's member shows when it is left unset: the item type's default.</summary>
    private Standing ItemDefault(ListItem item, string member) =>
        ItemSchema?.Properties.FirstOrDefault(property => property.Key == member).Value?.Default is { } fallback
            ? new Standing(fallback.ToJsonString(), null, new ValueSource(ValueSource.Default))
            : Standing.Nothing;

    private bool CanSave =>
        Input is not null && (
            _secretWhole && (IsObject || EntrySchema is not null) ? _whole.IsComplete
            : IsObject ? _props.Values.All(answer => answer.IsComplete) && ObjectAnswers.AreAnswered(Side!, _props, BlueprintAt)
            : ItemSchema is not null
                ? _items.All(item => item.Whole.IsComplete && item.Members.Values.All(answer => answer.IsComplete)
                    && (ItemSchema is not { Type: JsonSchemaType.Object } || ObjectAnswers.AreAnswered(ItemSchema, item.Members, member => ItemDefault(item, member))))
            : EntrySchema is not null ? MapEntry.AreComplete(_entries, EntrySchema)
            : _whole.IsComplete);

    private List<InputValueInput> Written()
    {
        if (_secretWhole && (IsObject || EntrySchema is not null))
            return _whole.Written(InputName) is { } secret ? [secret] : [];

        if (IsObject)
            return [.. _props.Select(pair => pair.Value.Written($"{InputName}.{pair.Key}")).OfType<InputValueInput>()];

        if (ItemSchema is { } itemSchema)
            return _items.Count == 0 ? [] : ListItem.Write(InputName, _items, itemSchema);

        if (EntrySchema is not null)
            return MapEntry.Write(InputName, _entries, EntrySchema);

        return _whole.Written(InputName) is { } value ? [value] : [];
    }

    private void SecretWholeChanged(bool secret)
    {
        _secretWhole = secret;

        if (secret)
            _whole.Mode = Answer.Secret;
    }

    private Task SaveValue() => Send(Written());

    private Task ClearValue() => Send([]);

    /// <summary>
    /// Replaces everything that the level says about the input. The version's values are sent in one command. A
    /// slot's values are sent with the slot they belong to, which is saved whole like every slot section. The sheet
    /// closes once the server has accepted them.
    /// </summary>
    private async Task Send(IReadOnlyList<InputValueInput> values)
    {
        await Act(async () => !SlotLevel
            ? MutationOutcome.From(await Orchestrator.SetEnvironmentDraftInput.ExecuteAsync(new SetEnvironmentDraftInputInput
            {
                Id = EnvironmentId,
                VersionId = VersionId,
                InputName = InputName,
                Values = [.. values],
                ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(EnvironmentId)
            }), data => data.SetEnvironmentDraftInput)
            : Slot is { } slot
                ? MutationOutcome.From(await Orchestrator.SetEnvironmentDraftSlot.ExecuteAsync(new SetEnvironmentDraftSlotInput
                {
                    Id = EnvironmentId,
                    VersionId = VersionId,
                    Replacing = slot.Name,
                    Slot = EnvironmentDraftInputs.Slot(slot, values:
                    [
                        .. Values.Where(existing => !IsUnder(existing.Name, InputName)).Select(EnvironmentDraftInputs.Value),
                        .. values
                    ]),
                    ExpectedConcurrencyToken = Edited.ConcurrencyTokenOf(EnvironmentId)
                }), data => data.SetEnvironmentDraftSlot)
                : new MutationOutcome(Succeeded: false, Message: $"This draft declares no slot '{SlotName}'."));

        if (Refusal is null)
            Dialog.Close(DialogResult.Ok(true));
    }

    private void Changed() => StateHasChanged();
}
