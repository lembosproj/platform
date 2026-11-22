namespace Lembos.Orchestrator.Application.Automation.Webhooks;

/// <summary>
/// The Portal's public origin: what every webhook event says it comes from, and where its links lead (ADR020).
/// </summary>
/// <remarks>
/// The host sets it from its configuration. A host that sets nothing gets <see cref="Unset"/>. An event owed to a
/// webhook then fails and says why, rather than going out with a source and links that lead nowhere. Links go through
/// the Portal's <c>/go</c> page, which turns a page's ids into its address, so this service never writes out the
/// Portal's routes.
/// </remarks>
public sealed record WebhookSourceConfiguration(Uri? PortalOrigin)
{
    public static readonly WebhookSourceConfiguration Unset = new((Uri?)null);

    /// <summary>
    /// The origin as an event's <c>source</c> carries it: scheme, host and port, with no trailing slash.
    /// </summary>
    /// <exception cref="InvalidOperationException">When the host has not configured where the Portal is.</exception>
    public string RequireOrigin() =>
        PortalOrigin?.GetLeftPart(UriPartial.Authority)
        ?? throw new InvalidOperationException(
            "The Portal's public origin is not configured (Webhooks:PortalUrl), so a webhook event can neither say where it "
            + "comes from nor link to anything.");

    /// <summary>An absolute link to a <paramref name="type"/>'s page, with what to open on it.</summary>
    public string Link(
        string type,
        Guid id,
        string? slot = null,
        Guid? release = null,
        string? version = null,
        Guid? workflow = null)
    {
        var query = new List<string> { $"type={Uri.EscapeDataString(type)}", $"id={id}" };

        if (slot is not null)
            query.Add($"slot={Uri.EscapeDataString(slot)}");
        if (release is { } releaseId)
            query.Add($"release={releaseId}");
        if (version is not null)
            query.Add($"version={Uri.EscapeDataString(version)}");
        if (workflow is { } workflowId)
            query.Add($"workflow={workflowId}");

        return $"{RequireOrigin()}/go?{string.Join('&', query)}";
    }
}
