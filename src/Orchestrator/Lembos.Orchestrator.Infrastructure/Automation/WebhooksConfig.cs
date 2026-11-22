using Lembos.Core.Configuration;

namespace Lembos.Orchestrator.Infrastructure.Automation;

/// <summary>What the platform's webhook events say about where they come from (ADR020).</summary>
public sealed class WebhooksConfig : IValidatableConfig
{
    public const string SectionName = "Webhooks";

    /// <summary>The Portal's public origin: every event's <c>source</c>, and the start of every link in one.</summary>
    /// <remarks>
    /// Optional at startup, so a host run alone needs nothing it would not use. Without it, an event owed to a webhook
    /// fails and says why, rather than going out with links that lead nowhere.
    /// </remarks>
    public string PortalUrl { get; set; } = string.Empty;

    public IEnumerable<string> Validate()
    {
        if (PortalUrl.Length > 0 && PortalOrigin is null)
        {
            yield return $"{SectionName}:PortalUrl is '{PortalUrl}'. Expected the Portal's origin, such as "
                         + "https://portal.example.org.";
        }
    }

    public Uri? PortalOrigin =>
        Uri.TryCreate(PortalUrl, UriKind.Absolute, out var portal) && portal.Scheme is "https" or "http" ? portal : null;
}
