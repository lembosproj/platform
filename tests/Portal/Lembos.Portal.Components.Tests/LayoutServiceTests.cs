using System.Text.Json;
using Lembos.Components.Models;
using Lembos.Components.Services;

namespace Lembos.Portal.Components.Tests;

/// <summary>How the shell settles its theme from the reader's choice, the system's setting and what it remembers.</summary>
[TestClass]
public class LayoutServiceTests
{
    // Why: the cookie's system setting was taken over the browser's answer, so a reader whose system had turned dark
    // since the cookie was written saw the page light until the system's watcher reported again; the browser tests
    // caught it as a dark page read as light, now and then.
    [TestMethod]
    public async Task ApplyLayoutState_TakesTheSystemsSettingNow_OverTheOneTheCookieRemembers_AndSavesIt()
    {
        // Given
        var cookies = new KeptCookies(new LayoutState { SystemDarkMode = false, ThemeMode = ThemeMode.System });
        var layout = new LayoutService(cookies);

        // When
        await layout.ApplyLayoutStateAsync(systemDarkMode: true);

        // Then
        Assert.IsTrue(layout.IsDarkMode);
        Assert.IsTrue(cookies.Saved!.SystemDarkMode);
    }

    // Why: a reader who chose light keeps light whatever the system says, and a cookie that already says what the
    // system says is not written again on every page.
    [TestMethod]
    public async Task ApplyLayoutState_KeepsTheReadersChoice_AndWritesNothingWhenTheCookieAgrees()
    {
        // Given
        var cookies = new KeptCookies(new LayoutState { SystemDarkMode = true, ThemeMode = ThemeMode.Light });
        var layout = new LayoutService(cookies);

        // When
        await layout.ApplyLayoutStateAsync(systemDarkMode: true);

        // Then
        Assert.IsFalse(layout.IsDarkMode);
        Assert.IsNull(cookies.Saved);
    }

    /// <summary>The layout cookie a browser holds: what was there to read, and what was saved.</summary>
    private sealed class KeptCookies(LayoutState? held) : ICookieService
    {
        public LayoutState? Saved { get; private set; }

        public Task<Cookie<T>?> GetAsync<T>(string key, JsonSerializerOptions? jsonSerializerOptions = null) =>
            Task.FromResult(held is T value ? new Cookie<T> { Key = key, Value = value } : null);

        public Task SetAsync<T>(string key, T value, DateTimeOffset? expiration = null, bool httpOnly = false,
            bool secure = false, CookieMode? cookieMode = null, JsonSerializerOptions? jsonSerializerOptions = null,
            CancellationToken cancellationToken = default)
        {
            Saved = value is LayoutState state ? state with { } : null;
            return Task.CompletedTask;
        }

        public Task<IEnumerable<Cookie>> GetAllAsync() => throw new NotSupportedException();

        public Task<Cookie?> GetAsync(string key) => throw new NotSupportedException();

        public Task<Cookie<T>> GetAsync<T>(string key, Func<T> getDefaultValue, JsonSerializerOptions? jsonSerializerOptions = null) =>
            throw new NotSupportedException();

        public Task<T?> GetValueAsync<T>(string key, JsonSerializerOptions? jsonSerializerOptions = null) =>
            throw new NotSupportedException();

        public Task<T> GetValueAsync<T>(string key, Func<T> getDefault, JsonSerializerOptions? jsonSerializerOptions = null) =>
            throw new NotSupportedException();

        public Task SetTextAsync(string key, string value, DateTimeOffset? expiration = null, bool httpOnly = false,
            bool secure = false, CookieMode? cookieMode = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SetAsync(Cookie cookie, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task SetAsync<T>(Cookie<T> cookie, JsonSerializerOptions? jsonSerializerOptions = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
