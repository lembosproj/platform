using Lembos.Core.Configuration;

namespace Lembos.Portal.WebApp.Configuration;

/// <summary>Per-address budgets for the Portal's own endpoints: signing in and out, and opening a circuit.</summary>
/// <remarks>
/// Nothing limits what an open circuit asks of the Orchestrator: it asks as the person at the keyboard, and only by
/// driving the interface. What a browser can do in a loop is open circuits and sign in. The address is the browser's,
/// after the forwarded-headers filter, so an office behind one address shares each window.
/// </remarks>
public sealed class RateLimitConfig : IValidatableConfig
{
    public const string SectionName = "RateLimit";

    /// <summary>
    /// <c>/account/login</c>, <c>/account/logout</c> and the two OpenID Connect callbacks.
    /// </summary>
    /// <remarks>
    /// Sixty a minute is thirty sign-ins, more than Identity's own window allows one address. So Identity, not the
    /// Portal, refuses a busy office. Each callback request redeems a code at Identity's token endpoint.
    /// </remarks>
    public RateLimitWindow SignIn { get; set; } = new() { PermitLimit = 60 };

    /// <summary>Negotiating the Blazor hub, which is how every tab opens a circuit.</summary>
    /// <remarks>
    /// 120 a minute, because every tab reconnects at once when a Portal pod restarts. Each circuit holds its pages'
    /// state in the pod's memory, so a loop that opens circuits is a denial of service.
    /// </remarks>
    public RateLimitWindow Hub { get; set; } = new() { PermitLimit = 120 };

    public IEnumerable<string> Validate() =>
        SignIn.Validate($"{SectionName}:{nameof(SignIn)}")
            .Concat(Hub.Validate($"{SectionName}:{nameof(Hub)}"));
}
