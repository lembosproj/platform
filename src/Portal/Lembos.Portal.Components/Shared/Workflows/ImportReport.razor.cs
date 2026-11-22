using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class ImportReport : ComponentBase
{
    /// <summary>Whether the draft took the reading. When it did not, the message says why.</summary>
    [Parameter, EditorRequired] public bool Imported { get; set; }

    /// <summary>What the import did, or why it did nothing.</summary>
    [Parameter, EditorRequired] public string Message { get; set; } = null!;
}
