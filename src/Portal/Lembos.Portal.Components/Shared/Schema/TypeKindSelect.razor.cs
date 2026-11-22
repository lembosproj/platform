using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Schema;

// The parameters are declared here rather than in @code, because dotnet format does not run the Razor generator:
// without them, format cannot see what a test renders the component with.
public partial class TypeKindSelect : ComponentBase
{
    [Parameter, EditorRequired] public SchemaTypeDraft Type { get; set; } = null!;

    /// <summary>The kinds offered, in the words of the level's tool (<see cref="SchemaTypeDraft.KindsFor"/>).</summary>
    [Parameter] public IReadOnlyList<(string Type, string Label)> Kinds { get; set; } = SchemaTypeDraft.KindsFor(null);

    [Parameter] public string Label { get; set; } = "Type";

    [Parameter] public bool ReadOnly { get; set; }

    /// <summary>Called when the kind changes, which changes what follows it.</summary>
    [Parameter] public EventCallback Changed { get; set; }
}
