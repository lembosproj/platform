using System.Text.Json;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.SeedWork;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    // Serialised rather than given a table, unlike a spec version's input values. The reason those
    // got one was the reference target: "which spec versions read this resource" has to be an indexed
    // lookup. Nothing asks an indexed question of an intent — resolution loads the version it belongs
    // to and reads the whole thing — so a column is the cheaper shape with nothing given up.
    private sealed record IntentEntryRecord(
        string EnvironmentRef,
        List<string> SlotNames,
        List<InputValueRecord>? InputOverrides,
        Dictionary<string, List<InputValueRecord>>? SlotOverrides = null,
        bool? HasEnvironmentLayer = null,
        List<MergeRuleRecord>? Rules = null,
        Dictionary<string, List<MergeRuleRecord>>? SlotRules = null,
        List<List<string>>? Rounds = null);

    /// <summary>
    /// A layer's rule for one input. The mode is stored by name, so a renamed enum member reads as an error.
    /// </summary>
    private sealed record MergeRuleRecord(string Input, string Mode, string? Key = null);

    private static MergeRuleRecord Record(InputMergeRule rule) => new(rule.InputName, rule.Mode.ToString(), rule.Key);

    private static List<MergeRuleRecord>? Records(IReadOnlyList<InputMergeRule> rules) =>
        rules.Count == 0 ? null : [.. rules.Select(Record)];

    // Like a value, a rule that no longer reads is dropped rather than thrown on: the layer then reads as it would with
    // no rule, which is what it did before rules existed.
    private static IEnumerable<InputMergeRule> Rules(IEnumerable<MergeRuleRecord>? records) =>
        (records ?? [])
            .Select(record => Enum.TryParse<InputMergeMode>(record.Mode, out var mode)
                ? new InputMergeRule(record.Input, mode, mode == InputMergeMode.Merge ? record.Key : null)
                : null)
            .OfType<InputMergeRule>();

    private static InputValueRecord Record(InputValue value) => InputValueRecord.Of(value);

    internal sealed class PlacementIntentConverter() : ValueConverter<PlacementIntent?, string?>(
        intent => intent == null ? null : JsonSerializer.Serialize(
            intent.Entries.Select(entry => new IntentEntryRecord(
                entry.EnvironmentRef.ToString(),
                entry.SlotNames.ToList(),
                entry.InputOverrides.Select(Record).ToList(),
                entry.SlotOverrides.Count == 0
                    ? null
                    : entry.SlotOverrides.ToDictionary(pair => pair.Key, pair => pair.Value.Select(Record).ToList()),
                entry.HasEnvironmentLayer ? true : null,
                Records(entry.EnvironmentRules),
                entry.SlotRules.Count == 0
                    ? null
                    : entry.SlotRules.ToDictionary(pair => pair.Key, pair => Records(pair.Value) ?? new List<MergeRuleRecord>()),
                RoundRecords(entry.SlotRounds))).ToList(),
            Json),
        json => json == null ? null : Rehydrate(json));

    private static List<List<string>>? RoundRecords(IReadOnlyList<IReadOnlyList<string>>? rounds) =>
        rounds is null ? null : [.. rounds.Select(round => round.ToList())];

    private static PlacementIntent? Rehydrate(string json)
    {
        var records = JsonSerializer.Deserialize<List<IntentEntryRecord>>(json, Json);

        if (records is null or [])
            return null;

        return new PlacementIntent(records.Select(record => new PlacementIntentEntry(
            EntityRef.Parse(record.EnvironmentRef),
            record.SlotNames,
            // A stored value whose shape no longer resolves is dropped rather than thrown on, for the
            // reason the slot converter gives: the value was checked when the version was published,
            // and a vocabulary that has since narrowed should not make an existing version unloadable.
            Values(record.InputOverrides),
            record.SlotOverrides?.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<InputValue>)[.. Values(pair.Value)]),
            record.HasEnvironmentLayer ?? false,
            Rules(record.Rules),
            record.SlotRules?.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<InputMergeRule>)[.. Rules(pair.Value)]),
            record.Rounds)));
    }

    private static IEnumerable<InputValue> Values(IEnumerable<InputValueRecord>? records) =>
        (records ?? [])
            .Select(TryRehydrate)
            .Where(value => value is not null)
            .Select(value => value!);

    internal sealed class PlacementIntentComparer() : ValueComparer<PlacementIntent?>(
        (left, right) => left == null ? right == null : left.Equals(right),
        intent => intent == null ? 0 : intent.GetHashCode(),
        intent => intent);
}
