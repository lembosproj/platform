using Lembos.Portal.Components.Shared.Schema;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Values;

/// <remarks>
/// The parameters are declared here rather than in the markup, so a test's C# sees them where the Razor generator does
/// not run.
/// </remarks>
public partial class MapAnswers : ComponentBase
{
    [Parameter, EditorRequired] public List<MapEntry> Entries { get; set; } = [];

    /// <summary>The type of every value. Null for any type.</summary>
    [Parameter] public JsonSchemaNode? ValueSchema { get; set; }

    [Parameter] public IReadOnlyList<AnswerTarget> Targets { get; set; } = [];

    [Parameter] public EventCallback OnChange { get; set; }

    /// <summary>The label for leaving unset an entry that the layer above holds, such as "Inherit".</summary>
    [Parameter] public string? UnsetLabel { get; set; } = "Inherit";

    /// <summary>
    /// The value an entry has while unset: the value from the layer above, or nothing for an entry only this layer has.
    /// </summary>
    [Parameter] public Func<string, Standing>? StandingOf { get; set; }

    /// <summary>
    /// Whether an entry may be removed. An entry the map above holds may not be, because a merge cannot take it away.
    /// </summary>
    [Parameter] public Func<MapEntry, bool>? CanRemove { get; set; }
}
