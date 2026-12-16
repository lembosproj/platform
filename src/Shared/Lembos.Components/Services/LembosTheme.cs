using MudBlazor;

namespace Lembos.Components.Services;

/// <summary>One theme for both applications.</summary>
/// <remarks>
/// Shared, not configured per app, because a sign-in page styled differently from the application it leads to looks
/// like a phishing page.
/// </remarks>
public static class LembosTheme
{
    public static MudTheme Create() => new()
    {
        PaletteLight =
            new PaletteLight
            {
                Primary = "#5B46E5",
                PrimaryDarken = "#4C3AC9",
                PrimaryLighten = "#7C6CF0",
                PrimaryContrastText = "#FFFFFF",
                // The status colours are drawn as text as well as fills, on white, on the page's grey and on their own
                // tints, so each is dark enough to be read at 4.5:1 on all three (WCAG 1.4.3).
                Secondary = "#005BC4",
                Info = "#005BC4",
                Success = "#267538",
                Warning = "#A34B08",
                Error = "#B91C22",
                Black = "#000000",
                White = "#FFFFFF",
                // Three tones rather than two near-whites: the page, the cards on it, and the recessed panels
                // inside a card (a graph's canvas, a document's bar). #FAFAFA against white was two percent
                // apart, and on a light screen panels side by side read as one sheet.
                Background = "#F4F4F5",
                BackgroundGray = "#EFEFF1",
                Surface = "#FFFFFF",
                AppbarBackground = "rgba(244,244,245,0.85)",
                AppbarText = "#000000",
                DrawerBackground = "#FFFFFF",
                DrawerText = "#171717",
                DrawerIcon = "#666666",
                TextPrimary = "#000000",
                TextSecondary = "#525252",
                TextDisabled = "#737373",
                ActionDefault = "#525252",
                ActionDisabled = "#737373",
                ActionDisabledBackground = "rgba(0,0,0,0.06)",
                Divider = "#E0E0E4",
                LinesDefault = "#E0E0E4",
                LinesInputs = "#A3A3A3",
                TableLines = "#E0E0E4",
                TableStriped = "rgba(0,0,0,0.025)",
                TableHover = "rgba(0,0,0,0.05)",
                GrayDefault = "#525252",
                GrayLight = "#E5E5E5",
                GrayLighter = "#F5F5F5",
                GrayDark = "#404040",
                GrayDarker = "#171717",
                HoverOpacity = 0.06,
                RippleOpacity = 0.10
            },
        PaletteDark = new PaletteDark
        {
            Primary = "#8B7CFF",
            PrimaryDarken = "#6E5EF0",
            PrimaryLighten = "#A99DFF",
            PrimaryContrastText = "#0A0A0A",
            Secondary = "#3291FF",
            Info = "#3291FF",
            Success = "#62C073",
            Warning = "#F5A623",
            Error = "#FF6369",
            Black = "#000000",
            Background = "#0A0A0A",
            BackgroundGray = "#101010",
            Surface = "#141414",
            AppbarBackground = "rgba(10,10,10,0.85)",
            AppbarText = "#EDEDED",
            DrawerBackground = "#0F0F0F",
            DrawerText = "#EDEDED",
            DrawerIcon = "#A1A1A1",
            TextPrimary = "#EDEDED",
            TextSecondary = "#A1A1A1",
            TextDisabled = "#666666",
            ActionDefault = "#A1A1A1",
            ActionDisabled = "#666666",
            ActionDisabledBackground = "rgba(255,255,255,0.06)",
            Divider = "#262626",
            LinesDefault = "#262626",
            LinesInputs = "#404040",
            TableLines = "#262626",
            TableStriped = "rgba(255,255,255,0.02)",
            TableHover = "rgba(255,255,255,0.05)",
            GrayDefault = "#A1A1A1",
            GrayLight = "#262626",
            GrayLighter = "#1A1A1A",
            GrayDark = "#666666",
            GrayDarker = "#101010",
            OverlayDark = "rgba(0,0,0,0.8)",
            HoverOpacity = 0.06,
            RippleOpacity = 0.10
        },
        // Narrower than MudBlazor's 240px: the longest entry is one word, and what the drawer does not take the pages'
        // tables do. The app bar is shorter than its 64px for the same reason: it holds one row of small controls, and
        // the height it does not take the pages do. Everything below the bar reads this value, not a number.
        LayoutProperties = new LayoutProperties { DrawerWidthLeft = "200px", AppbarHeight = "52px" },
        ZIndex = new ZIndex
        {
            AppBar = 1000,
            Drawer = 1100,
            Popover = 1200,
            Dialog = 2100,
            Snackbar = 2200,
            Tooltip = 2300,
        }
    };
}
