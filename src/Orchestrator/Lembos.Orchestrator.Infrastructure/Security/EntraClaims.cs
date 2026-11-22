using System.Text.Json;

namespace Lembos.Orchestrator.Infrastructure.Security;

/// <summary>
/// What a token Entra issued says, read from its payload without verifying it. It came from Entra over TLS to the
/// Orchestrator itself, and nothing is granted on what it says.
/// </summary>
/// <remarks>
/// Entra may change what a token carries without notice, so a missing claim, or a token that is not a JWT, reads as
/// nothing.
/// </remarks>
internal static class EntraClaims
{
    /// <summary>What <paramref name="read"/> finds in the payload, or the default when it cannot be read.</summary>
    public static T? Read<T>(string token, Func<JsonElement, T?> read)
    {
        var parts = token.Split('.');

        if (parts.Length < 2)
            return default;

        try
        {
            var padded = parts[1].Replace('-', '+').Replace('_', '/');
            using var payload = JsonDocument.Parse(
                Convert.FromBase64String(padded.PadRight(padded.Length + ((4 - (padded.Length % 4)) % 4), '=')));

            return read(payload.RootElement);
        }
        catch (Exception unreadable) when (unreadable is FormatException or JsonException)
        {
            return default;
        }
    }

    /// <summary>
    /// The name of the app the token was issued to, from <c>app_displayname</c>, a claim Entra's reference does not
    /// list. Null when Entra writes none.
    /// </summary>
    public static string? AppName(string token) =>
        Read(token, payload =>
            payload.TryGetProperty("app_displayname", out var name) && name.ValueKind == JsonValueKind.String
                && name.GetString() is { Length: > 0 } text
                ? text
                : null);
}
