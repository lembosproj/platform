using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Versions;

public partial class RenameDraftSheet : ComponentBase
{
    [Parameter] public string CurrentTag { get; set; } = string.Empty;

    [Parameter] public string Description { get; set; } = "The tag it is known by once published.";

    /// <summary>The page's command, with the new tag.</summary>
    [Parameter, EditorRequired] public Func<string, Task<MutationOutcome>> Rename { get; set; } = null!;

    /// <summary>Called with the new tag, so the page can keep the draft open under it.</summary>
    [Parameter] public Action<string>? OnRenamed { get; set; }
}
