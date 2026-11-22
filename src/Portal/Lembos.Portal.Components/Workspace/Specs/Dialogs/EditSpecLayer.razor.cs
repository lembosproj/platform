using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Workspace.Specs.Dialogs;

public partial class EditSpecLayer : SpecDraftSheet
{
    /// <summary>
    /// The layer to start on, by its key, when a place on the version's path asked for it. Its environment and slot are
    /// already chosen, and the author only saves. Without a key, or with one that the version cannot add, nothing is
    /// chosen.
    /// </summary>
    [Parameter] public string? LayerKey { get; set; }
}
