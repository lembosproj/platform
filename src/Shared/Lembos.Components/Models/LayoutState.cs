namespace Lembos.Components.Models;

/// <summary>What the shell remembers between visits.</summary>
public sealed record LayoutState
{
    public bool SystemDarkMode { get; set; } = true;
    public ThemeMode ThemeMode { get; set; } = ThemeMode.System;
}
