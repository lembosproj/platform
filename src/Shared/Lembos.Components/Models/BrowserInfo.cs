namespace Lembos.Components.Models;

/// <summary>What the browser can tell the server about itself, read once per circuit.</summary>
public sealed class BrowserInfo
{
    /// <summary>An IANA zone id, as <c>Intl.DateTimeFormat</c> reports it — for example "Europe/Tirane".</summary>
    public string? TimeZone { get; set; }

    public string? UserAgent { get; set; }
}
