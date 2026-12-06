using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Releases;

public partial class OutputValue : ComponentBase
{
    /// <summary>The value as the platform stores it, or null where there is none to show.</summary>
    [Parameter] public string? Json { get; set; }

    [Parameter] public bool Sensitive { get; set; }

    /// <summary>What to show in place of a value that is not there.</summary>
    [Parameter] public string Absent { get; set; } = "—";
}
