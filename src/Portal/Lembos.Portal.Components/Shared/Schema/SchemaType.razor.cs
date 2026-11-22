using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Schema;

// The parameters are declared here rather than in @code, because dotnet format does not run the Razor generator:
// without them, format cannot see what a test renders the component with.
public partial class SchemaType : ComponentBase
{
    /// <summary>The JSON Schema fragment. Null is shown as any.</summary>
    [Parameter] public string? Schema { get; set; }

    /// <summary>
    /// The type as words, the way a contract's row holds it. It is shown in place of <see cref="Schema"/>.
    /// </summary>
    [Parameter] public string? Text { get; set; }

    /// <summary>
    /// Whether a collection or an enum is shown by its kind, with the whole type on hover
    /// (<see cref="SchemaText.Brief(string)"/>).
    /// </summary>
    [Parameter] public bool Brief { get; set; }
}
