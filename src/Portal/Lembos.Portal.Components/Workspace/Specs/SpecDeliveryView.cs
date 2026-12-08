using Lembos.Core.Delivery;
using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Workspace.Specs;

/// <summary>
/// A spec version's placement and path, read into the designer's terms and written back as the wire takes them.
/// </summary>
/// <param name="Design">The arrangement, or null when the stored graph is one the stages cannot draw.</param>
/// <param name="Undrawn">Why it cannot be drawn, when it cannot.</param>
public sealed record SpecDeliveryView(DeliveryDesign? Design, string? Undrawn)
{
    public static IReadOnlyList<DesignStage> Stages(IEnumerable<IGetSpecAuthoring_Stages> stages) =>
        [.. stages.Select(stage => new DesignStage(stage.Value, stage.Order, stage.IsProduction))];

    /// <summary>The environments a version can name, in the designer's terms.</summary>
    /// <remarks>
    /// A slot's state is read from its instance, where it is kept. A slot that is not built yet has none. The enum's
    /// name is the spelling the designer compares against (<see cref="DeliveryDesign.DrainingState"/>).
    /// </remarks>
    public static IReadOnlyList<DesignEnvironment> Environments(
        IEnumerable<IGetSpecAuthoring_EnvironmentsConnection_Nodes> environments,
        IReadOnlyList<DesignStage> stages) =>
    [
        .. environments.Select(environment => new DesignEnvironment(
            environment.Id,
            environment.QualifiedName,
            environment.Stage,
            environment.StageOrder,
            stages.FirstOrDefault(stage => stage.Value == environment.Stage)?.IsProduction ?? false,
            [
                .. (environment.EffectiveVersion?.Slots ?? [])
                    .Where(slot => slot.Name is { Length: > 0 })
                    .Select(slot => environment.Instances.FirstOrDefault(instance =>
                            string.Equals(instance.SlotName, slot.Name, StringComparison.Ordinal)) is { } instance
                        ? new DesignSlot(slot.Name, slot.DependsOn ?? [], instance.SlotState?.ToString(), Realised: true, instance.DrainingUntil)
                        : new DesignSlot(slot.Name, slot.DependsOn ?? [], Realised: false))
            ]))
    ];

    /// <summary>
    /// The arrangement a version describes. A version that declares no path is drawn in the order its releases follow
    /// anyway: a stage at a time, in promotion order. It is written with that path the first time it is saved, so what
    /// is shown and what is stored are the same thing.
    /// </summary>
    public static SpecDeliveryView Read(
        ISpecVersionFields version,
        IReadOnlyList<DesignEnvironment> environments,
        IReadOnlyList<DesignStage> stages)
    {
        IReadOnlyList<DesignIntent> intent =
            [.. (version.Intent ?? []).Select(entry => new DesignIntent(entry.EnvironmentId, [.. entry.SlotNames], Rounds(entry)))];
        var graph = version.ReleaseGraph;

        var design = DeliveryDesign.Read(
            stages,
            environments,
            intent,
            graph?.Nodes.Select(node => new StoredNode(node.Key, node.EnvironmentId)).ToList(),
            graph?.Edges.Select(edge => new StoredEdge(edge.FromKey, edge.ToKey)).ToList());

        if (design is not null)
        {
            design.HasPath = true;
            return new SpecDeliveryView(design, null);
        }

        return new SpecDeliveryView(null, graph is null
            ? "This version names an environment the page cannot find — one may have been archived."
            : "This version's release path was written by hand, in a shape the stages cannot draw.");
    }

    /// <summary>
    /// Starts the arrangement again from the environments a version places in, and discards a path that the stages
    /// could not draw.
    /// </summary>
    public static DeliveryDesign Redraw(
        ISpecVersionFields version,
        IReadOnlyList<DesignEnvironment> environments,
        IReadOnlyList<DesignStage> stages)
    {
        var design = DeliveryDesign.Empty(stages);

        var placed = (version.Intent ?? [])
            .Select(entry => (Entry: entry, Environment: environments.FirstOrDefault(environment => environment.Id == entry.EnvironmentId)))
            .Where(pair => pair.Environment is not null)
            .OrderBy(pair => pair.Environment!.StageOrder);

        foreach (var (entry, environment) in placed)
            design.SetRounds(design.Add(environment!, entry.SlotNames), Rounds(entry));

        design.HasPath = true;
        return design;
    }

    /// <summary>The section as the delivery command takes it: each environment and its slots, and the path.</summary>
    public static SetInstanceSpecDraftDeliveryInput Input(Guid specId, Guid versionId, DeliveryDesign design) => new()
    {
        Id = specId,
        VersionId = versionId,
        // Null rather than an empty list when nothing is placed: the server reads that as asking to run nowhere.
        Placement = design.Intent() is { Count: > 0 } intent
            ? [.. intent.Select(entry => new SpecPlacementInput
            {
                EnvironmentId = entry.EnvironmentId,
                SlotNames = [.. entry.SlotNames],
                SlotRounds = entry.Rounds?.Select(round => (IReadOnlyList<string>)[.. round]).ToList()
            })]
            : null,
        ReleaseGraph = design is { HasPath: true, IsEmpty: false }
            ? new ReleaseGraphInput
            {
                Nodes = [.. design.Boxes.Select(box => new ReleaseNodeInput { Key = box.Key, EnvironmentId = box.EnvironmentId })],
                Edges = [.. design.Edges().Select(edge => new ReleaseEdgeInput { FromKey = edge.From, ToKey = edge.To })]
            }
            : null
    };

    /// <summary>The stage's own slot order as the version records it. Null when it follows the environment's.</summary>
    private static IReadOnlyList<IReadOnlyList<string>>? Rounds(ISpecPlacementFields entry) =>
        entry.SlotRounds?.Select(round => (IReadOnlyList<string>)[.. round]).ToList();
}
