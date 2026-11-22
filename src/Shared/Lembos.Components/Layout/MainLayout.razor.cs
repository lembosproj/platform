using Lembos.Components.Models;
using Lembos.Components.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using MudBlazor;

namespace Lembos.Components.Layout;

public partial class MainLayout : LayoutComponentBase, IDisposable
{
    private readonly MudTheme _theme = LembosTheme.Create();


    private MudThemeProvider _mudThemeProvider = null!;

    [Inject] private LayoutService LayoutService { get; set; } = null!;

    [Inject] private IPersistentSnackbar PersistentSnackbar { get; set; } = null!;

    [Inject] private IHttpContextAccessor? HttpContextAccessor { get; set; }

    [CascadingParameter] private HttpContext? HttpContext { get; set; }

    protected override async Task OnInitializedAsync()
    {
        // If we're prerendering on the server and an incoming request cookie contains saved shell
        // preferences, apply them now so the initial rendered markup reflects the user's choices even
        // though JS interop is not yet available.
        try
        {
            const string key = LayoutService.LayoutStateCookieName;
            var context = HttpContext ?? HttpContextAccessor?.HttpContext;
            if (context?.Request?.Cookies != null && context.Request.Cookies.TryGetValue(key, out var value) &&
                !string.IsNullOrEmpty(value))
            {
                var settings = new Cookie { Key = key, Value = value }.Cast<LayoutState>().Value;

                LayoutService.UpdateDarkModeState(settings.SystemDarkMode);
                LayoutService.UpdateThemeModeState(settings.ThemeMode);

                // Same reasoning as the theme, and the same window: a layout nested in this one reads the
                // drawer state while it initialises, which is after this runs and before interop exists.
                LayoutService.UpdateDrawerState(settings.DrawerOpen);
            }

            await PersistentSnackbar.RenderPersistedMessagesAsync();
        }
        catch
        {
            // be resilient if HttpContext is unavailable or parsing fails; fall back to normal flow
        }

        LayoutService.MajorUpdateOccurred += OnMajorUpdateOccured;
        await base.OnInitializedAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            var dark = await _mudThemeProvider.GetSystemDarkModeAsync();
            LayoutService.UpdateDarkModeState(dark);

            await LayoutService.ApplyLayoutStateAsync();

            await _mudThemeProvider.WatchSystemDarkModeAsync(LayoutService.OnSystemModeChangedAsync);

            StateHasChanged();
        }

        await base.OnAfterRenderAsync(firstRender);
    }

    public void Dispose()
    {
        LayoutService.MajorUpdateOccurred -= OnMajorUpdateOccured;
    }

    private void OnMajorUpdateOccured(object? sender, EventArgs e) => StateHasChanged();
}

