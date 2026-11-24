using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class CountChip : ComponentBase
{
    [Parameter, EditorRequired] public int Count { get; set; }
}
