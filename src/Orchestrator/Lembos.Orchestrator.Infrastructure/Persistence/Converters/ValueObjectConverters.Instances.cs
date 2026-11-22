using System.Text.Json;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.Instances;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    // A deployment is written as its constructor takes it, and its tool context as one of its types, so what is read
    // back is asked its invariants again.
    internal sealed class DeploymentListConverter() : ValueConverter<List<Deployment>, string>(
        deployments => JsonSerializer.Serialize(deployments, PolymorphicJson),
        json => JsonSerializer.Deserialize<List<Deployment>>(json, PolymorphicJson) ?? new List<Deployment>());

    // A drift check's finding, written as its constructor takes it, so what is read back is asked its invariants again.
    internal sealed class DriftFindingConverter() : ValueConverter<DriftFinding?, string?>(
        finding => finding == null ? null : JsonSerializer.Serialize(finding, PolymorphicJson),
        json => json == null ? null : JsonSerializer.Deserialize<DriftFinding>(json, PolymorphicJson));

    internal sealed class DeploymentListComparer() : ValueComparer<List<Deployment>>(
        (left, right) => left != null && right != null && left.SequenceEqual(right),
        deployments => deployments.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode())),
        deployments => deployments.ToList());
}
