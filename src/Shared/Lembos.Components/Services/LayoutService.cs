using Lembos.Components.Models;

namespace Lembos.Components.Services;

/// <summary>Holds the reader's theme preference and the dark mode state. Saves them in a cookie.</summary>
public class LayoutService(ICookieService cookieService)
{
    public const string LayoutStateCookieName = $".Lembos.{nameof(LayoutState)}";

    /// <summary>The reader's layout preferences. <see cref="IsDarkMode"/> is worked out from them.</summary>
    public LayoutState CurrentLayoutState { get; } = new();

    /// <summary>
    /// Whether dark mode is active. It is worked out from the reader's choice and the system's setting.
    /// </summary>
    public bool IsDarkMode { get; private set; }

    /// <summary>
    /// Whether the theme follows the system's theme changes. Only <see cref="CycleThemeModeAsync"/> sets it.
    /// </summary>
    public bool ObserveSystemDarkModeChange { get; private set; }

    /// <summary>Raised when a change needs the UI to refresh, such as a new theme.</summary>
    public event EventHandler? MajorUpdateOccurred;

    private void OnMajorUpdateOccurred() => MajorUpdateOccurred?.Invoke(this, EventArgs.Empty);

    /// <summary>Sets the theme mode, then works out <see cref="IsDarkMode"/>.</summary>
    /// <param name="themeMode">The new theme mode, or <c>null</c> to keep the current one.</param>
    public void UpdateThemeModeState(ThemeMode? themeMode = null)
    {
        if (themeMode.HasValue)
        {
            CurrentLayoutState.ThemeMode = themeMode.Value;
        }

        IsDarkMode = CurrentLayoutState.ThemeMode switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => CurrentLayoutState.SystemDarkMode
        };
    }

    /// <summary>Records the system's dark mode setting, then works out <see cref="IsDarkMode"/>.</summary>
    /// <param name="systemMode">Whether the system is in dark mode, or <c>null</c> to keep the known setting.</param>
    public void UpdateDarkModeState(bool? systemMode = null)
    {
        if (systemMode.HasValue)
        {
            CurrentLayoutState.SystemDarkMode = systemMode.Value;
        }

        IsDarkMode = CurrentLayoutState.ThemeMode switch
        {
            ThemeMode.Dark => true,
            ThemeMode.Light => false,
            _ => CurrentLayoutState.SystemDarkMode
        };
    }

    /// <summary>Applies the layout settings from the cookie, or saves the defaults when there is no cookie.</summary>
    public async Task ApplyLayoutStateAsync()
    {
        var cookie = await cookieService.GetAsync<LayoutState>(LayoutStateCookieName);
        if (cookie?.Value is null)
        {
            await cookieService.SetAsync(LayoutStateCookieName, CurrentLayoutState, DateTime.UtcNow.AddDays(400));
        }
        else
        {
            CurrentLayoutState.ThemeMode = cookie.Value.ThemeMode;
            CurrentLayoutState.SystemDarkMode = cookie.Value.SystemDarkMode;
        }

        UpdateDarkModeState();
    }

    public Task OnSystemModeChangedAsync(bool isSystemDarkMode)
    {
        CurrentLayoutState.SystemDarkMode = isSystemDarkMode;
        UpdateDarkModeState();
        OnMajorUpdateOccurred();
        return Task.CompletedTask;
    }

    /// <summary>Moves to the next theme mode (System, Light, Dark) and saves the new preference.</summary>
    public async Task CycleThemeModeAsync()
    {
        CurrentLayoutState.ThemeMode = NextThemeMode(CurrentLayoutState.ThemeMode);

        ObserveSystemDarkModeChange = CurrentLayoutState.ThemeMode == ThemeMode.System;
        UpdateDarkModeState();

        await cookieService.SetAsync(LayoutStateCookieName, CurrentLayoutState, DateTime.UtcNow.AddDays(400));

        OnMajorUpdateOccurred();
    }

    /// <summary>The mode <see cref="CycleThemeModeAsync"/> moves to from <paramref name="mode"/>.</summary>
    /// <remarks>Public so the toggle can name where a click goes without its own copy of the order.</remarks>
    public static ThemeMode NextThemeMode(ThemeMode mode) => mode switch
    {
        ThemeMode.System => ThemeMode.Light,
        ThemeMode.Light => ThemeMode.Dark,
        _ => ThemeMode.System
    };
}
