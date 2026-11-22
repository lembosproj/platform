using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Workspace.Specs.Dialogs;

public partial class EditSpecStage : SpecDraftSheet
{
    [Parameter, EditorRequired] public Guid EnvironmentId { get; set; }
}
