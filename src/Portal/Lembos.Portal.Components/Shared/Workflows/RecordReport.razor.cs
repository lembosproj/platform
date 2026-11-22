using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class RecordReport : ComponentBase
{
    /// <summary>How many of the reading's batches are stored so far.</summary>
    [Parameter, EditorRequired] public int Recorded { get; set; }

    /// <summary>How many batches the reading is sent in.</summary>
    [Parameter, EditorRequired] public int Batches { get; set; }
}
