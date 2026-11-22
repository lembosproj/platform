using System.Text.Json;
using System.Web;
using Lembos.Components.Models;
using Microsoft.JSInterop;

namespace Lembos.Components.Services;

/// <summary>Cookie access over a JavaScript module.</summary>
/// <remarks>
/// The module takes the name and value as arguments, so they stay data and never become code passed to <c>eval</c>.
/// This also keeps <c>'unsafe-eval'</c> out of the Content-Security-Policy.
/// </remarks>
internal sealed class JsInteropCookieService(IJSRuntime js) : ICookieService, IAsyncDisposable
{
    private const string ModulePath = "./_content/Lembos.Components/js/Lembos.Components.Cookies.js";

    private IJSObjectReference? _module;

    /// <remarks>
    /// Imported on first use, because a constructor cannot await and a statically rendered page has no JavaScript
    /// runtime to import into.
    /// </remarks>
    private async ValueTask<IJSObjectReference> ModuleAsync(CancellationToken cancellationToken = default) =>
        _module ??= await js.InvokeAsync<IJSObjectReference>("import", cancellationToken, ModulePath);

    /// <inheritdoc/>
    public async Task<IEnumerable<Cookie>> GetAllAsync()
    {
        var module = await ModuleAsync();
        var raw = await module.InvokeAsync<string>("readAll");

        if (string.IsNullOrWhiteSpace(raw))
            return [];

        return raw.Split("; ")
            .Select(ParseRawCookie);
    }

    /// <inheritdoc/>
    public async Task<Cookie?> GetAsync(string key)
        => (await GetAllAsync()).FirstOrDefault(c => c.Key == key);

    /// <inheritdoc/>
    public async Task<Cookie<T>?> GetAsync<T>(
        string key,
        JsonSerializerOptions? jsonSerializerOptions = null)
    {
        var rawCookie = await GetAsync(key);
        if (rawCookie is null || string.IsNullOrWhiteSpace(rawCookie.Value))
            return null;

        try
        {
            return rawCookie.Cast<T>(jsonSerializerOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task<Cookie<T>> GetAsync<T>(
        string key,
        Func<T> getDefaultValue,
        JsonSerializerOptions? jsonSerializerOptions = null)
    {
        var cookie = await GetAsync<T>(key, jsonSerializerOptions);
        return cookie ?? Cookie<T>.FromValue(key, getDefaultValue());
    }

    /// <inheritdoc/>
    public async Task<T?> GetValueAsync<T>(
        string key,
        JsonSerializerOptions? jsonSerializerOptions = null)
    {
        var cookie = await GetAsync<T>(key, jsonSerializerOptions);
        return cookie is null ? default : cookie.Value;
    }


    /// <inheritdoc/>
    public async Task<T> GetValueAsync<T>(
        string key,
        Func<T> getDefaultValue,
        JsonSerializerOptions? jsonSerializerOptions = null)
    {
        var cookie = await GetAsync(key, getDefaultValue, jsonSerializerOptions);
        return cookie.Value ?? getDefaultValue();
    }

    /// <inheritdoc/>
    public Task SetAsync<T>(
        string key,
        T value,
        DateTimeOffset? expiration = null,
        bool httpOnly = false,
        bool secure = false,
        CookieMode? cookieMode = null,
        JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default)
    {
        var cookie = Cookie.FromValue(key, value, jsonSerializerOptions);
        cookie.Expiration = expiration;
        cookie.HttpOnly = httpOnly;
        cookie.Secure = secure;
        cookie.SameSite = cookieMode;

        return SetAsync(cookie, cancellationToken);
    }

    /// <inheritdoc/>
    public Task SetTextAsync(
        string key,
        string value,
        DateTimeOffset? expiration = null,
        bool httpOnly = false,
        bool secure = false,
        CookieMode? cookieMode = null,
        CancellationToken cancellationToken = default)
        => SetInternalAsync(
            new Cookie
            {
                Key = key,
                Value = value,
                Expiration = expiration,
                HttpOnly = httpOnly,
                Secure = secure,
                SameSite = cookieMode
            },
            cancellationToken);

    /// <inheritdoc/>
    public Task SetAsync(
        Cookie cookie,
        CancellationToken cancellationToken = default)
        => SetInternalAsync(cookie, cancellationToken);

    /// <inheritdoc/>
    public Task SetAsync<T>(
        Cookie<T> cookie,
        JsonSerializerOptions? jsonSerializerOptions = null,
        CancellationToken cancellationToken = default)
    {
        var rawCookie = Cookie.From(cookie, jsonSerializerOptions);
        return SetInternalAsync(rawCookie, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task RemoveAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("Cookie key is required.");

        var module = await ModuleAsync(cancellationToken);

        // Encoded, which it never used to be. The name reaches the browser as one cookie attribute among
        // several, so an unencoded ';' or '=' in it forges the rest of them.
        await module.InvokeVoidAsync("remove", cancellationToken, HttpUtility.UrlEncode(key));
    }

    /* =========================
     * Helpers
     * ========================= */

    private static Cookie ParseRawCookie(string raw)
    {
        var decoded = HttpUtility.UrlDecode(raw);
        var parts = decoded.Split('=', 2);

        return new Cookie { Key = parts[0], Value = parts.Length > 1 ? parts[1] : string.Empty };
    }

    private async Task SetInternalAsync(
        Cookie cookie,
        CancellationToken cancellationToken)
    {
        if (cookie.HttpOnly)
            throw new InvalidOperationException(HttpOnlyFlagErrorMessage);

        if (cookie.Secure)
            throw new InvalidOperationException(SecureFlagErrorMessage);

        if (string.IsNullOrWhiteSpace(cookie.Key))
            throw new InvalidOperationException("Cookie key is required.");

        var module = await ModuleAsync(cancellationToken);

        // Encoded here rather than in the module, so the wire format is unchanged: HttpUtility.UrlEncode and
        // encodeURIComponent disagree about spaces, and ParseRawCookie decodes with the former.
        await module.InvokeVoidAsync(
            "write",
            cancellationToken,
            HttpUtility.UrlEncode(cookie.Key),
            HttpUtility.UrlEncode(cookie.Value),
            cookie.Expiration?.ToString("R"),
            cookie.SameSite?.ToString(),
            "/");
    }

    /// <remarks>
    /// A disconnected circuit throws on disposal. That is ignored, because the browser that held the reference is
    /// already gone.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        if (_module is null)
            return;

        try
        {
            await _module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
        }
    }

    private const string HttpOnlyFlagErrorMessage =
        $"HttpOnly cookies are not supported in this rendering environment. {CookieFlagsExplainMessage}";

    private const string SecureFlagErrorMessage =
        $"Secure cookies are not supported in this rendering environment. {CookieFlagsExplainMessage}";

    private const string CookieFlagsExplainMessage =
        "This service writes cookies from the browser through JavaScript, which cannot set either flag.";
}
