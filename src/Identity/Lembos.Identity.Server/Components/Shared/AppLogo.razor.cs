using Microsoft.AspNetCore.Components;

namespace Lembos.Identity.Server.Components.Shared;

/// <remarks>
/// In code-behind because the account page's C# reads the client ids, and dotnet format does not see members the
/// Razor generator emits.
/// </remarks>
public partial class AppLogo
{
    /// <summary>The Portal's client id: its key in this server's client registry (appsettings.json).</summary>
    public const string PortalClientId = "portal";

    /// <summary>Temporal's web UI, as the registry names it.</summary>
    public const string TemporalUiClientId = "temporal-ui";

    [Parameter, EditorRequired] public string ClientId { get; set; } = string.Empty;
}
