namespace Lembos.Components.Models;

/// <summary>
/// Which palette to render. <see cref="System"/> follows the operating system. It is the default, because a platform
/// tool is opened beside an IDE and an editor that already made that choice.
/// </summary>
public enum ThemeMode
{
    System = 0,
    Light = 1,
    Dark = 2
}
