using Microsoft.Extensions.Logging;

namespace Lembos.Components.Services;

/// <summary>A <see cref="TimeProvider"/> whose local zone is the <em>browser's</em>, not the server's.</summary>
/// <remarks>
/// Times shown in the server's zone look right in development, where both are one machine, and are wrong in a
/// deployment.
/// <para>
/// A separate scoped type, not a replacement for the built-in registration. The built-in <see cref="TimeProvider"/>
/// stays a singleton on system time, which token expiry and other security checks must use. Giving them the
/// browser's clock would let a client move them.
/// </para>
/// <para>
/// Until the browser reports its zone, <see cref="LocalTimeZone"/> falls back to the server's. The first render shows
/// server-local times and then corrects itself, which is better than blocking the render on an interop call.
/// </para>
/// </remarks>
public sealed class BrowserTimeProvider(ILoggerFactory loggerFactory) : TimeProvider
{
    private readonly ILogger _logger = loggerFactory.CreateLogger(typeof(BrowserTimeProvider));

    private TimeZoneInfo? _browserLocalTimeZone;

    public override TimeZoneInfo LocalTimeZone => _browserLocalTimeZone ?? base.LocalTimeZone;

    /// <summary>Adopts the zone the browser reported, or UTC when it names one this host cannot resolve.</summary>
    /// <remarks>
    /// UTC, not the server's zone, because the server's zone has nothing to do with the reader. UTC at least does not
    /// look like the reader's own clock.
    /// </remarks>
    public void SetBrowserTimeZone(string? timeZone)
    {
        if (string.IsNullOrEmpty(timeZone) || !TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var resolved))
        {
            _logger.LogWarning("Could not find time zone '{TimeZone}'. Defaulting to UTC.", timeZone);
            resolved = TimeZoneInfo.Utc;
        }

        _logger.LogDebug("Browser time zone set to '{TimeZone}' with UTC offset {UtcOffset}.",
            resolved.Id, resolved.BaseUtcOffset);

        _browserLocalTimeZone = resolved;
    }

    /// <summary>A UTC instant as the reader's local time.</summary>
    public DateTimeOffset ToLocal(DateTimeOffset instant) =>
        TimeZoneInfo.ConvertTime(instant, LocalTimeZone);
}
