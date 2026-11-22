using System.Text.Json;
using Lembos.Components.Models;

namespace Lembos.Components.Services;

/// <summary>Reads and writes browser cookies.</summary>
/// <remarks>
/// A cookie read back carries only its key and value. Browsers do not show other attributes, such as
/// <c>HttpOnly</c>, <c>Secure</c> and <c>SameSite</c>, to code.
/// </remarks>
public interface ICookieService
{
    public Task<IEnumerable<Cookie>> GetAllAsync();

    /// <inheritdoc cref="GetAsync{T}(string,JsonSerializerOptions)"/>
    public Task<Cookie?> GetAsync(string key);

    /// <inheritdoc cref="GetAsync{T}(string,Func{T},JsonSerializerOptions)"/>
    public Task<Cookie<T>?> GetAsync<T>(string key, JsonSerializerOptions? jsonSerializerOptions = null);

    /// <summary>Reads a cookie by its key.</summary>
    /// <param name="getDefaultValue">
    /// Makes the value of the cookie returned when the cookie is missing or its value does not deserialize.
    /// </param>
    public Task<Cookie<T>> GetAsync<T>(string key, Func<T> getDefaultValue,
        JsonSerializerOptions? jsonSerializerOptions = null);

    /// <inheritdoc cref="GetValueAsync{T}(string,Func{T},JsonSerializerOptions)"/>
    public Task<T?> GetValueAsync<T>(string key, JsonSerializerOptions? jsonSerializerOptions = null);

    /// <summary>Reads a cookie's value by its key.</summary>
    /// <param name="getDefault">
    /// Makes the value returned when the cookie is missing or its value does not deserialize.
    /// </param>
    public Task<T> GetValueAsync<T>(string key, Func<T> getDefault,
        JsonSerializerOptions? jsonSerializerOptions = null);

    /// <summary>
    /// Adds or updates a cookie whose value is <paramref name="value"/> as written, so <see cref="GetAsync(string)"/>
    /// reads it back unchanged.
    /// </summary>
    /// <remarks>Named apart from <c>SetAsync&lt;T&gt;</c>, which a plain string call would otherwise match too.</remarks>
    /// <param name="httpOnly">Must be <c>false</c>. This service throws for <c>true</c>.</param>
    /// <param name="secure">Must be <c>false</c>. This service throws for <c>true</c>.</param>
    /// <param name="cookieMode">The cookie's SameSite mode. <c>null</c> leaves the browser's default.</param>
    public Task SetTextAsync(string key, string value, DateTimeOffset? expiration = null, bool httpOnly = false,
        bool secure = false, CookieMode? cookieMode = null, CancellationToken cancellationToken = default);

    /// <summary>Adds or updates a cookie whose value is <paramref name="value"/> as Base64-encoded JSON.</summary>
    /// <param name="httpOnly">Must be <c>false</c>. This service throws for <c>true</c>.</param>
    /// <param name="secure">Must be <c>false</c>. This service throws for <c>true</c>.</param>
    /// <param name="cookieMode">The cookie's SameSite mode. <c>null</c> leaves the browser's default.</param>
    public Task SetAsync<T>(string key, T value, DateTimeOffset? expiration = null, bool httpOnly = false,
        bool secure = false, CookieMode? cookieMode = null, JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default);

    /// <summary>Adds or updates a browser cookie.</summary>
    /// <remarks>A cookie with <c>HttpOnly</c> or <c>Secure</c> set throws.</remarks>
    public Task SetAsync(Cookie cookie, CancellationToken cancellationToken = default);

    /// <inheritdoc cref="SetAsync(Cookie, CancellationToken)"/>
    public Task SetAsync<T>(Cookie<T> cookie, JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default);

    /// <summary>Removes a cookie by marking it as expired.</summary>
    public Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}
