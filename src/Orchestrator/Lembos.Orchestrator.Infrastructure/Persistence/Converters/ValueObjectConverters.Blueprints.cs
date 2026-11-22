using System.Text.Json;
using System.Text.Json.Serialization;
using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    /// <summary>One target generation, as a blueprint version's <c>GeneratesTargets</c> column holds it.</summary>
    /// <remarks>
    /// References are stored as written, such as <c>environment.outputs.cluster_endpoint</c>, and read back through the
    /// vocabulary that accepted them. So a stored mapping cannot mean something the author could not have written.
    /// </remarks>
    private sealed record TargetGenerationRecord(
        string Level,
        string Type,
        string Method,
        Dictionary<string, string> Connection);

    internal sealed class TargetGenerationListConverter() : ValueConverter<List<TargetGeneration>, string>(
        generations => JsonSerializer.Serialize(
            generations.Select(generation => new TargetGenerationRecord(
                generation.Level.ToString(),
                generation.Type.ToString(),
                generation.Method.ToString(),
                generation.Connection.ToDictionary(entry => entry.Key, entry => entry.Value.ToString()))),
            Json),
        json => (JsonSerializer.Deserialize<List<TargetGenerationRecord>>(json, Json) ?? new List<TargetGenerationRecord>())
            .Select(record => ReadGeneration(record))
            .ToList());

    internal sealed class TargetGenerationListComparer() : ValueComparer<List<TargetGeneration>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        generations => generations.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        generations => generations.ToList());

    private static TargetGeneration ReadGeneration(TargetGenerationRecord record) =>
        new(Enum.Parse<EnvironmentLevel>(record.Level),
            Enum.Parse<ExecutionTargetType>(record.Type),
            Enum.Parse<CredentialMethod>(record.Method),
            record.Connection.ToDictionary(
                entry => entry.Key,
                entry => ValueVocabulary.TryResolveConnectionReference(entry.Value, out var reference, out var error)
                    ? reference
                    : throw new InvalidOperationException($"Stored target mapping '{entry.Value}' does not read: {error}")));

    /// <summary>One output fallback, as a blueprint version's <c>OutputFallbacks</c> column holds it.</summary>
    /// <remarks>Stored as written, and read back through the parser that accepted it.</remarks>
    private sealed record OutputFallbackRecord(string Name, string Written);

    internal sealed class OutputFallbackListConverter() : ValueConverter<List<OutputFallback>, string>(
        fallbacks => JsonSerializer.Serialize(
            fallbacks.Select(fallback => new OutputFallbackRecord(fallback.Name, fallback.Written)),
            Json),
        json => (JsonSerializer.Deserialize<List<OutputFallbackRecord>>(json, Json) ?? new List<OutputFallbackRecord>())
            .Select(record => OutputFallback.Parse(record.Name, record.Written))
            .ToList());

    internal sealed class OutputFallbackListComparer() : ValueComparer<List<OutputFallback>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        fallbacks => fallbacks.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        fallbacks => fallbacks.ToList());

    private sealed record DimensionRecord(string Name, string? Description);

    internal sealed class DimensionListConverter() : ValueConverter<List<DimensionDefinition>, string>(
        dimensions => JsonSerializer.Serialize(
            dimensions.Select(dimension => new DimensionRecord(dimension.Name, dimension.Description)), Json),
        json => (JsonSerializer.Deserialize<List<DimensionRecord>>(json, Json) ?? new List<DimensionRecord>())
            .Select(record => new DimensionDefinition(record.Name, record.Description))
            .ToList());

    internal sealed class DimensionListComparer() : ValueComparer<List<DimensionDefinition>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        dimensions => dimensions.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        dimensions => dimensions.ToList());

    /// <summary>One provider configuration a module needs, as the module was read to describe it.</summary>
    private sealed record ProviderRequirementRecord(
        string LocalName,
        string Source,
        string? Alias,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ConfiguredByModule = false);

    /// <summary>
    /// Stores a provider requirement as its module described it, and reads it back through
    /// <see cref="ProviderRequirement.For"/>. The case the platform made of it is never stored.
    /// </summary>
    /// <remarks>
    /// The one variant not stored by its <c>type</c>. The closed source table decides which case a requirement is
    /// (ADR011), so a provider the platform learns to configure is answered on the next load, without reading the
    /// module again.
    /// </remarks>
    private sealed class ProviderRequirementJson : JsonConverter<ProviderRequirement>
    {
        public override ProviderRequirement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var record = JsonSerializer.Deserialize<ProviderRequirementRecord>(ref reader, options)
                         ?? throw new JsonException("A provider requirement was stored as nothing.");

            return ProviderRequirement.For(record.LocalName, record.Source, record.Alias, record.ConfiguredByModule);
        }

        public override void Write(Utf8JsonWriter writer, ProviderRequirement value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(
                writer,
                new ProviderRequirementRecord(
                    value.LocalName, value.Source, value.Alias, value is ModuleConfiguredProviderRequirement),
                options);
    }

    internal sealed class ProviderRequirementListConverter() : ValueConverter<List<ProviderRequirement>, string>(
        requirements => JsonSerializer.Serialize(requirements, PolymorphicJson),
        json => JsonSerializer.Deserialize<List<ProviderRequirement>>(json, PolymorphicJson) ?? new List<ProviderRequirement>());

    internal sealed class ProviderRequirementListComparer() : ValueComparer<List<ProviderRequirement>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        requirements => requirements.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        requirements => requirements.ToList());
}
