using System.Text.Json;
using System.Text.Json.Serialization;
using Lembos.Orchestrator.Domain.Aggregates.Catalog;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;
using Lembos.Orchestrator.Domain.SeedWork;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

/// <summary>Conversions for the value objects that are stored rather than joined.</summary>
/// <remarks>
/// Collections of value objects are stored as JSON text, not as child tables, because they are read and replaced whole.
/// Text rather than <c>jsonb</c> keeps the mapping provider-agnostic, so the repository tests run on SQLite. Every
/// converter reads through the value objects' own constructors and parsers, so a row that breaks an invariant fails on
/// read.
/// </remarks>
internal static partial class ValueObjectConverters
{
    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    // ── Single-column value objects ──

    internal sealed class LifecycleStageConverter() : ValueConverter<LifecycleStage, string>(
        stage => stage.Value,
        value => LifecycleStage.Parse(value));

    internal sealed class EntityRefConverter() : ValueConverter<EntityRef, string>(
        reference => reference.ToString(),
        value => EntityRef.Parse(value));

    internal sealed class NullableEntityRefConverter() : ValueConverter<EntityRef?, string?>(
        reference => reference == null ? null : reference.ToString(),
        value => value == null ? null : EntityRef.Parse(value));

    // ── Collections stored as JSON ──

    internal sealed class StringListConverter() : ValueConverter<List<string>, string>(
        items => JsonSerializer.Serialize(items, Json),
        json => JsonSerializer.Deserialize<List<string>>(json, Json) ?? new List<string>());

    internal sealed class StringListComparer() : ValueComparer<List<string>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right, StringComparer.Ordinal),
        items => items.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode(StringComparison.Ordinal))),
        items => items.ToList());

    internal sealed class GuidListConverter() : ValueConverter<List<Guid>, string>(
        items => JsonSerializer.Serialize(items, Json),
        json => JsonSerializer.Deserialize<List<Guid>>(json, Json) ?? new List<Guid>());

    internal sealed class GuidListComparer() : ValueComparer<List<Guid>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        items => items.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        items => items.ToList());

    internal sealed class EntityRefListConverter() : ValueConverter<List<EntityRef>, string>(
        references => JsonSerializer.Serialize(references.Select(reference => reference.ToString()), Json),
        json => (JsonSerializer.Deserialize<List<string>>(json, Json) ?? new List<string>())
            .Select(EntityRef.Parse)
            .ToList());

    internal sealed class EntityRefListComparer() : ValueComparer<List<EntityRef>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        references => references.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        references => references.ToList());

    /// <summary>The PEM and when it was added. The parser works out the id and algorithm again on read.</summary>
    private sealed record StoredKey(string PublicKey, DateTimeOffset AddedAt);

    internal sealed class ServiceAccountKeyListConverter() : ValueConverter<List<ServiceAccountKey>, string>(
        keys => JsonSerializer.Serialize(keys.Select(key => new StoredKey(key.PublicKeyPem, key.AddedAt)), Json),
        json => (JsonSerializer.Deserialize<List<StoredKey>>(json, Json) ?? new List<StoredKey>())
            .Select(stored => ServiceAccountKey.Parse(stored.PublicKey, stored.AddedAt))
            .ToList());

    internal sealed class ServiceAccountKeyListComparer() : ValueComparer<List<ServiceAccountKey>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        keys => keys.Aggregate(0, (hash, key) => HashCode.Combine(hash, key.GetHashCode())),
        keys => keys.ToList());

    // ── References, read and written by the subject files ──

    /// <summary>
    /// A reference in the form an author writes it, or null. A method rather than <c>?.</c>, because a converter's
    /// lambda is an expression tree, which has no null-propagating operator.
    /// </summary>
    private static string? Written(ValueReference? reference) => reference?.ToString();

    /// <summary>An entity reference as text, or null. A method for the same reason as the one above.</summary>
    private static string? Written(EntityRef? reference) => reference?.ToString();

    private static EntityRef? ReadRef(string? written) =>
        string.IsNullOrWhiteSpace(written) ? null : EntityRef.Parse(written);
}
