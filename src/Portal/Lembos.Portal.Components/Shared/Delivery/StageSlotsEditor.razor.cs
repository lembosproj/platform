using Lembos.Core.Delivery;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Delivery;

public partial class StageSlotsEditor : ComponentBase
{
    /// <summary>The environment whose slots are chosen.</summary>
    [Parameter, EditorRequired] public DesignEnvironment Environment { get; set; } = null!;

    /// <summary>The slots chosen.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<string> Slots { get; set; } = [];

    [Parameter] public EventCallback<IReadOnlyList<string>> SlotsChanged { get; set; }

    /// <summary>
    /// The stage's own order, as rounds of slots deployed together. Null follows the environment's order (ADR015).
    /// </summary>
    [Parameter] public IReadOnlyList<IReadOnlyList<string>>? Rounds { get; set; }

    [Parameter] public EventCallback<IReadOnlyList<IReadOnlyList<string>>?> RoundsChanged { get; set; }
}
