using System.Text.Json;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.States;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    // ── State the platform keeps ──

    /// <summary>A state's versions, read whole with it — there are never more than it keeps.</summary>
    internal sealed class StateVersionListConverter() : ValueConverter<List<StateVersion>, string>(
        versions => JsonSerializer.Serialize(versions, Json),
        json => JsonSerializer.Deserialize<List<StateVersion>>(json, Json) ?? new List<StateVersion>());

    internal sealed class StateVersionListComparer() : ValueComparer<List<StateVersion>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        versions => versions.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        versions => versions.ToList());
}
