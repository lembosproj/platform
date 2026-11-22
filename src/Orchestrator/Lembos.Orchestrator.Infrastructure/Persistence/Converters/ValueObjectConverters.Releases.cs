using System.Text.Json;
using Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;
using Lembos.Orchestrator.Domain.SeedWork;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Lembos.Orchestrator.Infrastructure.Persistence.Converters;

internal static partial class ValueObjectConverters
{
    private sealed record ReleaseNodeRecord(string Key, string EnvironmentRef);

    private sealed record ReleaseEdgeRecord(string? FromKey, string ToKey);

    private sealed record ReleaseGraphRecord(
        List<ReleaseNodeRecord> Nodes,
        List<ReleaseEdgeRecord> Edges);

    internal sealed class ReleaseGraphConverter() : ValueConverter<ReleaseGraph?, string?>(
        graph => graph == null ? null : JsonSerializer.Serialize(
            new ReleaseGraphRecord(
                graph.Nodes.Select(node => new ReleaseNodeRecord(node.Key, node.EnvironmentRef.ToString())).ToList(),
                graph.Edges.Select(edge => new ReleaseEdgeRecord(edge.FromKey, edge.ToKey)).ToList()),
            Json),
        json => json == null ? null : RehydrateGraph(json));

    private static ReleaseGraph? RehydrateGraph(string json)
    {
        var record = JsonSerializer.Deserialize<ReleaseGraphRecord>(json, Json);

        if (record is null || record.Nodes is null or [])
            return null;

        return new ReleaseGraph(
            record.Nodes.Select(node => new ReleaseNode(node.Key, EntityRef.Parse(node.EnvironmentRef))),
            (record.Edges ?? []).Select(edge => new ReleaseEdge(edge.FromKey, edge.ToKey)));
    }

    internal sealed class ReleaseGraphComparer() : ValueComparer<ReleaseGraph?>(
        (left, right) => left == null ? right == null : left.Equals(right),
        graph => graph == null ? 0 : graph.GetHashCode(),
        graph => graph);
}
