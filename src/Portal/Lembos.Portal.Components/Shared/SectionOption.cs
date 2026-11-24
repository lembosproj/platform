using MudBlazor;

namespace Lembos.Portal.Components.Shared;

/// <summary>One section a <see cref="SectionPicker"/> offers: a detail page's tab, a module's kind.</summary>
/// <param name="Count">What it counts, as a chip after the label. Nothing is drawn for null or zero.</param>
/// <param name="Permission">Offered only to a reader who holds it, as the rail offers a kind.</param>
/// <param name="Note">Said after the label of a section that cannot be opened, such as "not built yet".</param>
public sealed record SectionOption(
    string Label,
    string? Icon = null,
    int? Count = null,
    Color IconColor = Color.Inherit,
    string? Permission = null,
    bool Disabled = false,
    string? Note = null);
