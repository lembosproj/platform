using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class VerificationReport : ComponentBase
{
    [Parameter, EditorRequired] public VerificationStatus Status { get; set; }

    [Parameter] public string? Message { get; set; }
}
