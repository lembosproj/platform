using Lembos.Core.Delivery;
using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Delivery;

public partial class DeliveryDesigner : ComponentBase
{
    [Parameter, EditorRequired] public DeliveryDesign Design { get; set; } = null!;

    /// <summary>
    /// Every environment a version could run in, with its stage, its slots and the slots each depends on.
    /// </summary>
    [Parameter, EditorRequired] public IReadOnlyList<DesignEnvironment> Environments { get; set; } = [];

    /// <summary>A stage's Edit, on a draft. Without it, the path is shown with nothing to press.</summary>
    [Parameter] public EventCallback<DesignBox> EditStage { get; set; }

    /// <summary>
    /// What the version leaves, as the server works it out: a placement that is still in a place the version no longer
    /// names.
    /// </summary>
    [Parameter] public IReadOnlyList<ISpecDepartureFields> Departures { get; set; } = [];

    /// <summary>
    /// The tool the version's blueprint deploys with. Each slot's card shows the tool's mark, as a release's card does.
    /// </summary>
    [Parameter] public string? Tool { get; set; }

    /// <summary>
    /// Where a place leads for its inputs, by its layer key: an environment's id, or <c>id/slot</c>. An environment's
    /// box and a slot's card open this link. It leads to the place's layer, or on a draft to the sheet that adds one. A
    /// place that it gives no link for opens nothing. Without it, nothing on the path opens.
    /// </summary>
    [Parameter] public Func<string, LayerLink?>? LayerLinks { get; set; }

    /// <summary>
    /// What a release is asked at each environment's entry gate now, as the server works it out (ADR015).
    /// </summary>
    [Parameter] public IReadOnlyList<IEntryGateFields> Gates { get; set; } = [];

    /// <summary>
    /// The sheet that an entry gate opens when it asks something, by the gate's environment id. A gate that asks
    /// nothing opens nothing. Without it, no gate opens anything.
    /// </summary>
    [Parameter] public Func<Guid, string?>? GateLinks { get; set; }

    /// <summary>Each slot card's place, by its node's key, as the graph was last laid out.</summary>
    private Dictionary<string, string> _slotOf = new(StringComparer.Ordinal);
}

/// <summary>Where a place on a version's path leads for its inputs: its own layer, or the sheet that adds it.</summary>
/// <param name="Adds">Whether the place has no layer yet, and the address adds it.</param>
public sealed record LayerLink(string Href, bool Adds);
