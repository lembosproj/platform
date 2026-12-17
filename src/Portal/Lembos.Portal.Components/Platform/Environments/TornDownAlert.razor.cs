using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Environments;

public partial class TornDownAlert : ComponentBase
{
    /// <summary>What Rebuild brings back, as the server says it, for an environment that is torn down.</summary>
    [Parameter, EditorRequired] public IGetEnvironment_Environment_Rebuild Rebuild { get; set; } = null!;

    [Parameter] public EventCallback OnRebuild { get; set; }

    /// <summary>What being torn down means here, and what Rebuild does or why it cannot run now.</summary>
    internal string Explained =>
        "Nothing stands, and publishing builds nothing here. "
        + (Rebuild.Refusal ?? $"Rebuild builds the foundation and {SlotsInWords(Rebuild.SlotNames)} again, as one build.");

    /// <summary>"slot 'eu'", "slots 'eu' and 'us'".</summary>
    public static string SlotsInWords(IReadOnlyList<string> slots) =>
        slots.Count == 1
            ? $"slot '{slots[0]}'"
            : $"slots {string.Join(", ", slots.SkipLast(1).Select(slot => $"'{slot}'"))} and '{slots[^1]}'";
}
