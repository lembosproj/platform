using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class IdentityReport : ComponentBase
{
    [Parameter, EditorRequired] public VerificationStatus Status { get; set; }

    [Parameter] public string? Message { get; set; }

    /// <summary>Who the issuer says the credential is. Set only when the issuer accepted the credential.</summary>
    [Parameter] public string? AuthenticatedAs { get; set; }
}
