using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class FilterMenu : ComponentBase
{
    [Parameter, EditorRequired] public string Label { get; set; } = string.Empty;

    /// <summary>The chosen value, or null for no filter.</summary>
    [Parameter] public string? Value { get; set; }

    [Parameter] public EventCallback<string?> ValueChanged { get; set; }

    /// <summary>Each choice: the value the query takes, and the words the reader sees.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<(string Value, string Text)> Options { get; set; } = [];

    /// <summary>Draws each choice's vendor mark beside it, for a facet whose values are providers.</summary>
    [Parameter] public bool Branded { get; set; }

    /// <summary>The glyph drawn for a branded choice that has no mark of its own.</summary>
    [Parameter] public string? Fallback { get; set; }

    /// <summary>
    /// The glyph drawn for a value that has no vendor mark, when the values need different glyphs. When it returns
    /// null, <see cref="Fallback"/> is drawn.
    /// </summary>
    [Parameter] public Func<string, string?>? FallbackOf { get; set; }

    /// <summary>What the menu calls no filter, such as "Any" or "Any time".</summary>
    [Parameter] public string AnyText { get; set; } = "Any";

    /// <summary>Set inside the filters' sheet, where the facet is a select (see <see cref="FilterForm"/>).</summary>
    [CascadingParameter] private FilterForm? Form { get; set; }

    private string TextOf(string? value) =>
        string.IsNullOrEmpty(value) ? AnyText : Options.FirstOrDefault(option => option.Value == value).Text ?? value;

    private Task SelectAsync(string? value) => ChooseAsync(string.IsNullOrEmpty(value) ? null : value);

    private string Current =>
        Value is null ? AnyText : Options.FirstOrDefault(option => option.Value == Value).Text ?? Value;

    /// <summary>
    /// Reported even when it is the choice already made. A choice can open something, such as a custom range's
    /// calendar, and choosing it again is how the reader gets back to it.
    /// </summary>
    private Task ChooseAsync(string? value) => ValueChanged.InvokeAsync(value);

    /// <summary>
    /// Whether the pill's menu is open, for <c>aria-expanded</c>, so that the pill is announced as the control that
    /// opens the menu.
    /// </summary>
    private bool _open;
}
