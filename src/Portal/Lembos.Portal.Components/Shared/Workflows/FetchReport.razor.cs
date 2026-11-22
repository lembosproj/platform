using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class FetchReport : ComponentBase
{
    [Parameter, EditorRequired] public AvailabilityStatus Availability { get; set; }

    /// <summary>What the reference resolved to. Set only when it resolved.</summary>
    [Parameter] public string? Digest { get; set; }

    [Parameter] public string? Message { get; set; }
}
