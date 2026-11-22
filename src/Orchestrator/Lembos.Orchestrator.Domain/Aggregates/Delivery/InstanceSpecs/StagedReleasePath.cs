using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>One environment of a path made by stage: where it is, its node's key, and its stage.</summary>
public sealed record StagedStop(EntityRef EnvironmentRef, string Key, int StageOrder);

/// <summary>
/// A path made by stage (ADR015): a node per environment, the environments of one stage together, and each later stage
/// once every stage below it has finished.
/// </summary>
/// <remarks>
/// One rule for every path proposed, whether generated from a spec's intent or suggested for an author to edit, so a
/// stage means the same in both. The order between an environment's slots is not part of the path.
/// </remarks>
public static class StagedReleasePath
{
    public static ReleaseGraph For(IReadOnlyCollection<StagedStop> stops)
    {
        ArgumentNullException.ThrowIfNull(stops);

        var stages = stops.GroupBy(stop => stop.StageOrder).OrderBy(stage => stage.Key).Select(stage => stage.ToList()).ToList();
        var edges = new List<ReleaseEdge>();

        foreach (var (stage, index) in stages.Select((stage, index) => (stage, index)))
        {
            // Entered from every environment of the stage below.
            foreach (var stop in stage)
            {
                if (index == 0)
                    edges.Add(new ReleaseEdge(null, stop.Key));
                else
                    edges.AddRange(stages[index - 1].Select(below => new ReleaseEdge(below.Key, stop.Key)));
            }
        }

        return new ReleaseGraph(
            stages.SelectMany(stage => stage.Select(stop => new ReleaseNode(stop.Key, stop.EnvironmentRef))), edges);
    }
}
