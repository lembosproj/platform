namespace Lembos.Components.Models;

/// <summary>What the shell remembers between visits.</summary>
public sealed record LayoutState
{
    public bool SystemDarkMode { get; set; } = true;
    public ThemeMode ThemeMode { get; set; } = ThemeMode.System;

    /// <summary>Whether the navigation drawer is expanded, or <c>null</c> while nobody has chosen.</summary>
    public bool? DrawerOpen { get; set; }
}
