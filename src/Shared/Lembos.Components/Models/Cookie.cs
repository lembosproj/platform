using System.Text;
using System.Text.Json;

namespace Lembos.Components.Models;

/// <inheritdoc cref="Cookie{T}"/>
public sealed class Cookie : Cookie<string>
{
    /// <summary>Creates a cookie whose value is <paramref name="value"/> as Base64-encoded JSON.</summary>
    public static Cookie FromValue<T>(string key, T value, JsonSerializerOptions? jsonSerializerOptions)
        => new() { Key = key, Value = SerializeToBase64(value, jsonSerializerOptions) };

    /// <summary>Creates a copy of a typed cookie whose value is the typed value as Base64-encoded JSON.</summary>
    public static Cookie From<T>(Cookie<T> cookie, JsonSerializerOptions? jsonSerializerOptions)
        => new()
        {
            Key = cookie.Key,
            Value = SerializeToBase64(cookie.Value, jsonSerializerOptions),
            Expiration = cookie.Expiration,
            HttpOnly = cookie.HttpOnly,
            Secure = cookie.Secure,
            SameSite = cookie.SameSite
        };

    /// <summary>Reads this cookie's value as Base64-encoded JSON of a <typeparamref name="TNew"/>.</summary>
    public Cookie<TNew> Cast<TNew>(JsonSerializerOptions? jsonSerializerOptions = null)
        => new()
        {
            Key = Key,
            Value = DeserializeFromBase64<TNew>(Value, jsonSerializerOptions)!,
            Expiration = Expiration,
            HttpOnly = HttpOnly,
            Secure = Secure,
            SameSite = SameSite
        };

    private static string SerializeToBase64<T>(
        T value,
        JsonSerializerOptions? options)
    {
        var json = JsonSerializer.Serialize(value, options);
        var bytes = Encoding.UTF8.GetBytes(json);
        return Convert.ToBase64String(bytes);
    }

    private static T? DeserializeFromBase64<T>(
        string base64,
        JsonSerializerOptions? options)
    {
        var bytes = Convert.FromBase64String(base64);
        var json = Encoding.UTF8.GetString(bytes);
        return JsonSerializer.Deserialize<T>(json, options);
    }
}

/// <summary>A browser cookie.</summary>
/// <remarks>
/// A cookie read from the browser carries only its key and value. Browsers do not show other attributes, such as
/// <c>HttpOnly</c>, <c>Secure</c> and <c>SameSite</c>, to code.
/// </remarks>
public class Cookie<T>
{
    public required string Key { get; init; }
    public required T Value { get; init; }

    public DateTimeOffset? Expiration { get; set; }
    public bool HttpOnly { get; set; }
    public bool Secure { get; set; }
    public CookieMode? SameSite { get; set; }

    public static Cookie<T> FromValue(string key, T value)
        => new() { Key = key, Value = value };
}
