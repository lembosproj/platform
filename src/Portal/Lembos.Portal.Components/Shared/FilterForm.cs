namespace Lembos.Portal.Components.Shared;

/// <summary>
/// Cascaded by the filters' sheet (<c>ModuleBrowser</c>), so that a <c>FilterToggle</c>, <c>FilterMenu</c> or
/// <c>FilterPopover</c> inside it is drawn as a form field rather than as a pill.
/// </summary>
/// <remarks>
/// Pills suit a row above rows: each is the size of its value, and the row stays one line. A sheet is a form, with
/// the room a labelled field needs, and there a pill that opens a menu of its own is one click more than a select.
/// The page declares each filter once and does not know where it is drawn.
/// </remarks>
public sealed class FilterForm
{
    public static FilterForm Instance { get; } = new();

    private FilterForm() { }
}
