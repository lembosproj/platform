using System.Text.Json;
using System.Text.Json.Serialization;
using Lembos.Orchestrator.Domain.Aggregates.Governance.Policies;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    /// <summary>
    /// A version's rules, each stored as its type and what its constructor takes, and read back through that
    /// constructor. A stored rule that breaks an invariant, such as an operator its fact does not support, fails on
    /// read.
    /// </summary>
    internal sealed class PolicyRuleListConverter() : ValueConverter<List<PolicyRule>, string>(
        rules => JsonSerializer.Serialize(rules, PolymorphicJson),
        json => JsonSerializer.Deserialize<List<PolicyRule>>(json, PolymorphicJson) ?? new List<PolicyRule>());

    internal sealed class PolicyRuleListComparer() : ValueComparer<List<PolicyRule>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        rules => rules.Aggregate(0, (hash, rule) => HashCode.Combine(hash, rule.GetHashCode())),
        rules => rules.ToList());

    /// <summary>
    /// A fact inside a value, written as its field and read back through the closed set. A rule on a fact the platform
    /// no longer supplies fails on read.
    /// </summary>
    private sealed class PolicyFactJson : JsonConverter<PolicyFact>
    {
        public override PolicyFact Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            PolicyFact.Parse(reader.GetString() ?? throw new JsonException("A policy fact is written as a string."));

        public override void Write(Utf8JsonWriter writer, PolicyFact value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Field);
    }
}
