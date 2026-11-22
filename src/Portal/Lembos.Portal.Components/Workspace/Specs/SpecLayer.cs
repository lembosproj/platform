using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Values;

namespace Lembos.Portal.Components.Workspace.Specs;

/// <summary>
/// One layer of a spec version's inputs: the version's own (Common), what one environment it is placed in reads
/// instead, or what one slot there reads over that. A slot reads the nearest layer that says something.
/// </summary>
public sealed record SpecLayer(Guid? EnvironmentId = null, string? SlotName = null)
{
    public static readonly SpecLayer Common = new();

    public bool IsCommon => EnvironmentId is null;

    /// <summary>
    /// What the URL and a dialog's <c>for</c> call it: <c>common</c>, an environment's id, or <c>id/slot</c>.
    /// </summary>
    public string Key => EnvironmentId is not { } id ? "common" : SlotName is null ? $"{id}" : $"{id}/{SlotName}";

    public static SpecLayer Parse(string? key)
    {
        if (key is null or "common")
            return Common;

        var parts = key.Split('/', 2);
        return Guid.TryParse(parts[0], out var id) ? new SpecLayer(id, parts.Length > 1 ? parts[1] : null) : Common;
    }

    public string Label(Func<Guid, string?> environmentName) =>
        EnvironmentId is not { } id ? "Common"
        : SlotName is null ? environmentName(id) ?? "One environment"
        : $"{environmentName(id) ?? "One environment"} · {SlotName}";

    /// <summary>
    /// The layer above this one. For an environment it is Common, and for a slot it is its environment's layer.
    /// </summary>
    public SpecLayer? Above => IsCommon ? null : SlotName is null ? Common : this with { SlotName = null };

    /// <summary>What this layer itself sets.</summary>
    public IReadOnlyList<IInputValueFields> ValuesIn(ISpecVersionFields version)
    {
        if (EnvironmentId is not { } id)
            return version.InputValues;

        var entry = version.Intent?.FirstOrDefault(candidate => candidate.EnvironmentId == id);

        return SlotName is null
            ? entry?.InputOverrides ?? []
            : entry?.SlotOverrides?.FirstOrDefault(slot => slot.SlotName == SlotName)?.InputValues ?? [];
    }

    /// <summary>
    /// How each input this layer sets lies over the layer above. Common has none, because it is the base.
    /// </summary>
    public IReadOnlyList<IInputMergeRuleFields> RulesIn(ISpecVersionFields version)
    {
        if (EnvironmentId is not { } id)
            return [];

        var entry = version.Intent?.FirstOrDefault(candidate => candidate.EnvironmentId == id);

        return SlotName is null
            ? entry?.InputRules ?? []
            : entry?.SlotOverrides?.FirstOrDefault(slot => slot.SlotName == SlotName)?.Rules ?? [];
    }

    /// <summary>This layer's rule for one input; null where it has none.</summary>
    public IInputMergeRuleFields? RuleFor(ISpecVersionFields version, string input) =>
        RulesIn(version).FirstOrDefault(rule => rule.InputName == input);

    /// <summary>
    /// What something running at this layer reads: every layer down to this one, where the nearest layer wins.
    /// </summary>
    public IReadOnlyList<IInputValueFields> Reads(ISpecVersionFields version)
    {
        var resolved = new Dictionary<string, IInputValueFields>(StringComparer.Ordinal);

        foreach (var layer in Path())
        {
            foreach (var value in layer.ValuesIn(version))
                resolved[value.Name] = value;
        }

        return [.. resolved.Values];
    }

    private IEnumerable<SpecLayer> Path()
    {
        if (Above is { } above)
        {
            foreach (var layer in above.Path())
                yield return layer;
        }

        yield return this;
    }

    /// <summary>
    /// Whether this layer still names a place that the version is placed in. A layer for any other place is gone.
    /// </summary>
    public bool IsPlacedIn(ISpecVersionFields version) =>
        EnvironmentId is not { } id
        || version.Intent?.FirstOrDefault(entry => entry.EnvironmentId == id) is { } entry
           && (SlotName is null || entry.SlotNames.Contains(SlotName));

    /// <summary>The layers a version has: Common, then every environment and slot given a layer of its own.</summary>
    public static IReadOnlyList<SpecLayer> Of(ISpecVersionFields version) =>
    [
        Common,
        .. (version.Intent ?? []).SelectMany(entry =>
            (entry.HasEnvironmentLayer || entry.InputOverrides.Count > 0 ? [new SpecLayer(entry.EnvironmentId)] : Array.Empty<SpecLayer>())
                .Concat((entry.SlotOverrides ?? []).Select(slot => new SpecLayer(entry.EnvironmentId, slot.SlotName))))
    ];

    /// <summary>Every layer the version could have: each environment it is placed in, and each slot of it.</summary>
    public static IReadOnlyList<SpecLayer> Possible(ISpecVersionFields version) =>
    [
        .. (version.Intent ?? []).SelectMany(entry =>
            new[] { new SpecLayer(entry.EnvironmentId) }.Concat(entry.SlotNames.Select(slot => new SpecLayer(entry.EnvironmentId, slot))))
    ];

    /// <summary>The whole section, with this layer added and saying nothing yet. Adding the layer saves this.</summary>
    public SetInstanceSpecDraftInputsInput With(Guid specId, ISpecVersionFields version) =>
        Section(specId, version, layer => layer == this ? [] : Kept(layer, version));

    /// <summary>
    /// The whole section without this layer. Removing the layer saves this, and what the layer set goes with it.
    /// </summary>
    public SetInstanceSpecDraftInputsInput Without(Guid specId, ISpecVersionFields version) =>
        Section(specId, version, layer => layer == this ? null : Kept(layer, version));

    /// <summary>
    /// The whole section, with what this layer says about <paramref name="name"/> replaced by <paramref name="value"/>,
    /// or taken out when <paramref name="value"/> is null. All layers are one section and are saved together.
    /// </summary>
    public SetInstanceSpecDraftInputsInput Replacing(Guid specId, ISpecVersionFields version, string name, InputValueInput? value) =>
        Section(specId, version, layer => layer != this
            ? Kept(layer, version)
            : [
                .. layer.ValuesIn(version).Where(existing => existing.Name != name).Select(SpecVocabulary.Input),
                .. value is not null ? [value] : Array.Empty<InputValueInput>()
            ]);

    /// <summary>
    /// The whole section, with everything this layer says about <paramref name="input"/>, the input itself and its
    /// members, replaced by <paramref name="values"/>.
    /// </summary>
    /// <param name="input">
    /// An input, or a property of one that has a sheet of its own, such as <c>ingress.annotations</c>.
    /// </param>
    /// <param name="rule">
    /// How the input lies over the layer above at this layer. Null for no rule. Common takes none.
    /// </param>
    /// <param name="keep">
    /// Places under <paramref name="input"/> that another sheet edits. They are left as they are.
    /// </param>
    public SetInstanceSpecDraftInputsInput ReplacingInput(
        Guid specId, ISpecVersionFields version, string input, IReadOnlyList<InputValueInput> values, InputMergeRuleInput? rule = null,
        IReadOnlyList<string>? keep = null) =>
        Section(specId, version,
            layer => layer != this
                ? Kept(layer, version)
                : [
                    .. layer.ValuesIn(version)
                        .Where(existing => !IsWithin(existing.Name, input) || (keep ?? []).Any(kept => IsWithin(existing.Name, kept)))
                        .Select(existing => Without(existing, input)),
                    .. values
                ],
            layer => layer != this
                ? KeptRules(layer, version)
                : [
                    .. KeptRules(layer, version).Where(existing => existing.InputName != input),
                    .. rule is not null && !IsCommon ? [rule] : Array.Empty<InputMergeRuleInput>()
                ]);

    /// <summary>
    /// A value as it is sent back, without <paramref name="input"/> when the input is written inside it whole. So a
    /// property that has its own sheet is written once, by that sheet, and not also in the object around it.
    /// </summary>
    private static InputValueInput Without(IInputValueFields value, string input)
    {
        var sent = SpecVocabulary.Input(value);

        if (!input.StartsWith(value.Name + ".", StringComparison.Ordinal) || value.LiteralJson() is not { } json)
            return sent;

        var root = System.Text.Json.Nodes.JsonNode.Parse(json);
        var segments = input[(value.Name.Length + 1)..].Split('.');
        var parent = root;

        foreach (var segment in segments[..^1])
            parent = (parent as System.Text.Json.Nodes.JsonObject)?[segment];

        if (parent is System.Text.Json.Nodes.JsonObject fields && fields.Remove(segments[^1]))
            sent.Expression = ValueExpressions.Literal(root!.ToJsonString());

        return sent;
    }

    /// <summary>
    /// Whether a value's name is <paramref name="input"/> or a part of it, such as a member or an item.
    /// </summary>
    private static bool IsWithin(string name, string input) =>
        name == input
        || name.StartsWith(input + ".", StringComparison.Ordinal)
        || name.StartsWith(input + "[", StringComparison.Ordinal);

    /// <summary>What a layer says now, if the version has the layer. Null when it does not.</summary>
    private static List<InputValueInput>? Kept(SpecLayer layer, ISpecVersionFields version) =>
        layer.IsCommon || Of(version).Contains(layer) ? [.. layer.ValuesIn(version).Select(SpecVocabulary.Input)] : null;

    /// <summary>The rules a layer applies now, as they are sent back.</summary>
    private static List<InputMergeRuleInput> KeptRules(SpecLayer layer, ISpecVersionFields version) =>
        [.. layer.RulesIn(version).Select(rule => new InputMergeRuleInput { InputName = rule.InputName, Mode = rule.Mode, Key = rule.Key })];

    /// <summary>
    /// Every layer the version could have, each with what <paramref name="valuesOf"/> says. A layer for which it
    /// returns null is left out.
    /// </summary>
    private static SetInstanceSpecDraftInputsInput Section(
        Guid specId, ISpecVersionFields version, Func<SpecLayer, List<InputValueInput>?> valuesOf,
        Func<SpecLayer, List<InputMergeRuleInput>>? rulesOf = null)
    {
        rulesOf ??= layer => KeptRules(layer, version);

        var places = version.Intent ?? [];

        return new SetInstanceSpecDraftInputsInput
        {
            Id = specId,
            VersionId = version.Id,
            InputValues = valuesOf(Common) ?? [],
            Overrides =
            [
                .. places
                    .Select(entry => (entry.EnvironmentId, Values: valuesOf(new SpecLayer(entry.EnvironmentId))))
                    .Where(entry => entry.Values is not null)
                    .Select(entry => new EnvironmentInputOverridesInput
                    {
                        EnvironmentId = entry.EnvironmentId,
                        InputValues = entry.Values!,
                        Rules = rulesOf(new SpecLayer(entry.EnvironmentId))
                    })
            ],
            SlotOverrides =
            [
                .. places
                    .SelectMany(entry => entry.SlotNames.Select(slot => (entry.EnvironmentId, Slot: slot, Values: valuesOf(new SpecLayer(entry.EnvironmentId, slot)))))
                    .Where(entry => entry.Values is not null)
                    .Select(entry => new SlotInputOverridesInput
                    {
                        EnvironmentId = entry.EnvironmentId,
                        SlotName = entry.Slot,
                        InputValues = entry.Values!,
                        Rules = rulesOf(new SpecLayer(entry.EnvironmentId, entry.Slot))
                    })
            ]
        };
    }
}
