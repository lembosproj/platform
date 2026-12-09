using System.Text.Json;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Environments;
using Lembos.Orchestrator.Domain.SeedWork;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    internal sealed class EnvironmentStageConverter() : ValueConverter<EnvironmentStage, string>(
        stage => stage.Value,
        value => EnvironmentStage.Parse(value));

    // Nullable variants exist because an optional value object needs the annotation to match: an unset
    // selector field is a legitimate "matches anything", not a missing value to be defaulted.
    internal sealed class NullableEnvironmentStageConverter() : ValueConverter<EnvironmentStage?, string?>(
        stage => stage == null ? null : stage.Value,
        value => value == null ? null : EnvironmentStage.Parse(value));

    // ── Targets an environment names ──

    /// <summary>One target an environment names, as a version's, a slot's and a realisation's JSON hold it.</summary>
    /// <remarks>
    /// Read back through the entry's constructor, which checks its rules again: a region only where the target takes
    /// one.
    /// </remarks>
    private sealed record EnvironmentTargetRecord(
        string TargetRef, string Type, string? Alias = null, string? Region = null);

    private static EnvironmentTargetRecord Write(EnvironmentTarget target) =>
        new(target.TargetRef.ToString(), target.Type.ToString(), target.Alias, target.Region);

    private static EnvironmentTarget Read(EnvironmentTargetRecord record) =>
        new(EntityRef.Parse(record.TargetRef), Enum.Parse<ExecutionTargetType>(record.Type), record.Alias, record.Region);

    internal sealed class EnvironmentTargetListConverter() : ValueConverter<List<EnvironmentTarget>, string>(
        targets => JsonSerializer.Serialize(targets.Select(Write), Json),
        json => (JsonSerializer.Deserialize<List<EnvironmentTargetRecord>>(json, Json) ?? new List<EnvironmentTargetRecord>())
            .Select(Read)
            .ToList());

    internal sealed class EnvironmentTargetListComparer() : ValueComparer<List<EnvironmentTarget>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        targets => targets.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        targets => targets.ToList());

    // ── Slot references ──

    private sealed record SlotReferenceRecord(string EnvironmentRef, string SlotName);

    internal sealed class SlotReferenceListConverter() : ValueConverter<List<SlotReference>, string>(
        slots => JsonSerializer.Serialize(
            slots.Select(slot => new SlotReferenceRecord(slot.EnvironmentRef.ToString(), slot.SlotName)), Json),
        json => (JsonSerializer.Deserialize<List<SlotReferenceRecord>>(json, Json) ?? new List<SlotReferenceRecord>())
            .Select(record => new SlotReference(EntityRef.Parse(record.EnvironmentRef), record.SlotName))
            .ToList());

    internal sealed class SlotReferenceListComparer() : ValueComparer<List<SlotReference>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        slots => slots.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        slots => slots.ToList());

    internal sealed class SlotDimensionListConverter() : ValueConverter<List<SlotDimension>, string>(
        dimensions => JsonSerializer.Serialize(
            dimensions.Select(dimension => new SlotDimensionRecord(dimension.Key, dimension.Value)), Json),
        json => (JsonSerializer.Deserialize<List<SlotDimensionRecord>>(json, Json) ?? new List<SlotDimensionRecord>())
            .Select(record => new SlotDimension(record.Key, record.Value))
            .ToList());

    internal sealed class SlotDimensionListComparer() : ValueComparer<List<SlotDimension>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        dimensions => dimensions.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        dimensions => dimensions.ToList());

    private sealed record SlotDimensionRecord(string Key, string Value);

    /// <param name="Sensitive">
    /// Whether the value must be masked where it is shown. Older rows have no value, which reads as false, as they
    /// meant.
    /// </param>
    private sealed record NamedValueRecord(string Name, string Json, bool Sensitive = false);

    /// <summary>
    /// What an environment publishes as <c>environment.outputs.*</c>. A column rather than a table, because it is read
    /// whole whenever anything resolves against the environment, and nothing looks up a value by name across
    /// environments.
    /// </summary>
    internal sealed class EnvironmentOutputListConverter() : ValueConverter<List<EnvironmentOutput>, string>(
        values => JsonSerializer.Serialize(
            values.Select(value => new NamedValueRecord(value.Name, value.Json, value.Sensitive)), Json),
        json => (JsonSerializer.Deserialize<List<NamedValueRecord>>(json, Json) ?? new List<NamedValueRecord>())
            .Select(record => new EnvironmentOutput(record.Name, record.Json, record.Sensitive))
            .ToList());

    internal sealed class EnvironmentOutputListComparer() : ValueComparer<List<EnvironmentOutput>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        values => values.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        values => values.ToList());

    /// <summary>One slot, as a version's <c>Slots</c> column holds it: everything the slot declares.</summary>
    /// <remarks>
    /// The nullable members are missing from older rows. They read as null, which means a slot that inherits its
    /// targets and builds nothing of its own.
    /// </remarks>
    private sealed record SlotRecord(
        string Name,
        List<string> Dimensions,
        List<NamedValueRecord> OutputOverrides,
        List<EnvironmentTargetRecord>? Targets = null,
        List<InputValueRecord>? InputValues = null,
        List<string>? DependsOn = null);

    /// <summary>
    /// The slots a version declares. A column rather than a table, because they are read whole with their version and
    /// nothing looks one up across versions: a <c>SlotInstance</c> is keyed on the slot's name, not on a row.
    /// </summary>
    internal sealed class SlotDefinitionListConverter() : ValueConverter<List<SlotDefinition>, string>(
        slots => JsonSerializer.Serialize(
            slots.Select(slot => new SlotRecord(
                slot.Name,
                slot.Dimensions.Select(dimension => dimension.ToString()).ToList(),
                slot.OutputOverrides.Select(output => new NamedValueRecord(output.Name, output.Json, output.Sensitive)).ToList(),
                slot.Targets.Select(Write).ToList(),
                slot.InputValues.Select(InputValueRecord.Of).ToList(),
                slot.DependsOn.ToList())),
            Json),
        json => (JsonSerializer.Deserialize<List<SlotRecord>>(json, Json) ?? new List<SlotRecord>())
            .Select(record => new SlotDefinition(
                record.Name,
                record.Dimensions.Select(SlotDimension.Parse),
                record.OutputOverrides.Select(output => new EnvironmentOutput(output.Name, output.Json, output.Sensitive)),
                (record.Targets ?? new List<EnvironmentTargetRecord>()).Select(Read),
                (record.InputValues ?? new List<InputValueRecord>()).Select(value => Rehydrate(value)),
                record.DependsOn ?? new List<string>()))
            .ToList());

    internal sealed class SlotDefinitionListComparer() : ValueComparer<List<SlotDefinition>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        slots => slots.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        slots => slots.ToList());

}
