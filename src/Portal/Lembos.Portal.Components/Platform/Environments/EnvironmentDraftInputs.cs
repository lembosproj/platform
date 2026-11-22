using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Values;

namespace Lembos.Portal.Components.Platform.Environments;

/// <summary>
/// A draft's parts in the shape that the section commands take them back. A slot is saved whole, so a sheet that
/// changes one field of it sends every other field unchanged, never a default in its place.
/// </summary>
public static class EnvironmentDraftInputs
{
    /// <summary>The slot as stored, as an input. The sheet that edits a part can replace that part.</summary>
    public static SlotDefinitionInput Slot(
        IGetEnvironment_Environment_EffectiveVersion_Slots slot,
        string? name = null,
        IReadOnlyList<SlotDimensionInput>? dimensions = null,
        IReadOnlyList<InputValueInput>? values = null,
        IReadOnlyList<EnvironmentOutputInput>? overrides = null) => new()
        {
            Name = name ?? slot.Name,
            DependsOn = slot.DependsOn,
            Targets = [.. (slot.Targets ?? []).Select(Target)],
            Dimensions = dimensions ?? [.. (slot.Dimensions ?? []).Select(dimension => new SlotDimensionInput { Key = dimension.Key, Value = dimension.Value })],
            OutputOverrides = overrides ?? [.. (slot.OutputOverrides ?? []).Select(Output)],
            InputValues = values ?? [.. (slot.InputValues ?? []).Select(Value)]
        };

    /// <summary>A target a slot names, as stored.</summary>
    public static TargetEntryInput Target(ISlotTargetFields target) =>
        new() { TargetId = target.TargetId, Alias = target.Alias, Region = target.Region };

    /// <summary>
    /// A slot's output as stored, including its sensitivity. Without the sensitivity, a save would store a secret as
    /// plain text.
    /// </summary>
    public static EnvironmentOutputInput Output(IGetEnvironment_Environment_EffectiveVersion_Slots_OutputOverrides output) =>
        new() { Name = output.Name, Json = output.Json, Sensitive = output.Sensitive };

    /// <summary>A stored value as an input, unchanged from how it was read.</summary>
    public static InputValueInput Value(IInputValueFields value) => value.ToInput();

    /// <summary>
    /// What a version or a slot supplies, as one JSON object keyed by input name. See <see cref="SuppliedValues"/>.
    /// </summary>
    public static string? SuppliedJson(IReadOnlyList<IInputValueFields>? values) => SuppliedValues.Json(values);

    /// <summary>One supplied value as its author wrote it — a reference in the form it was written.</summary>
    public static string Describe(IInputValueFields value) => value.Expression.Written;
}
