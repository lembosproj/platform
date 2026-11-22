using Lembos.Core.Configuration;

namespace Lembos.Platform.Worker.Workflows.Notifications.Configuration;

/// <summary>How notifications leave the platform from here, beyond the inbox (ADR019).</summary>
public sealed class NotificationsConfig : IValidatableConfig
{
    public const string SectionName = "Notifications";

    /// <summary>The Portal's public origin, which every link a notification carries starts with.</summary>
    /// <remarks>
    /// Optional, so a worker run alone needs nothing it does not use. A delivery made without it fails and says so,
    /// rather than send a message that leads nowhere.
    /// </remarks>
    public string PortalUrl { get; set; } = string.Empty;

    public IEnumerable<string> Validate()
    {
        if (PortalUrl.Length > 0
            && !(Uri.TryCreate(PortalUrl, UriKind.Absolute, out var portal) && portal.Scheme is "https" or "http"))
        {
            yield return $"{SectionName}:PortalUrl is '{PortalUrl}'. Expected the Portal's origin, such as "
                         + "https://portal.example.org.";
        }
    }
}
