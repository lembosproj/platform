using System.Text.Json;
using Lembos.Core.Authorization;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    /// <summary>
    /// Reads permissions through <see cref="Permission.Parse"/>, so a permission no longer in the closed set fails on
    /// read rather than disappearing from a role.
    /// </summary>
    internal sealed class PermissionListConverter() : ValueConverter<List<Permission>, string>(
        permissions => JsonSerializer.Serialize(permissions.Select(permission => permission.ToString()), Json),
        json => (JsonSerializer.Deserialize<List<string>>(json, Json) ?? new List<string>())
            .Select(Permission.Parse)
            .ToList());

    internal sealed class PermissionListComparer() : ValueComparer<List<Permission>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        permissions => permissions.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        permissions => permissions.ToList());
}
