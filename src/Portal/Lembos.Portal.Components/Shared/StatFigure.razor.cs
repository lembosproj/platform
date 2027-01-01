using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

public partial class StatFigure : ComponentBase
{
    /// <summary>The question this figure answers, in one or two words.</summary>
    [Parameter, EditorRequired] public string Label { get; set; } = string.Empty;

    /// <summary>The answer. Short enough that five of these fit on one line.</summary>
    [Parameter, EditorRequired] public string Value { get; set; } = string.Empty;

    /// <summary>
    /// A short note that carries information, such as a count, an age or a caveat.
    /// </summary>
    /// <remarks>
    /// It is not for explaining what the label means. That is what <see cref="Hint"/> is for, and it takes no room at
    /// all.
    /// </remarks>
    [Parameter] public string? Detail { get; set; }

    /// <summary>What the label means, for a reader who does not already know. Shown on hover.</summary>
    [Parameter] public string? Hint { get; set; }

    /// <summary>Where this figure links to, if anywhere. A figure that names a problem links to it.</summary>
    [Parameter] public string? Href { get; set; }

    /// <summary>
    /// How this figure is shown: ordinary, or needing attention.
    /// </summary>
    /// <remarks>
    /// Deliberately not the full severity scale. A band is read at a glance, and a colour code with five values is not.
    /// A reader needs to know only "is any of this a problem", and the page below tells them which kind.
    /// </remarks>
    [Parameter] public Color Tone { get; set; } = Color.Default;

    /// <summary>Whether the read behind this figure is still running. The figure then shows a placeholder.</summary>
    [Parameter] public bool Busy { get; set; }

    /// <summary>
    /// Why the read behind this figure failed, in the server's words, or null when it did not.
    /// </summary>
    /// <remarks>
    /// The figure then says that it could not be read, whatever <see cref="Value"/> says. A page works its figures out
    /// from what it has, so after a failed read it would count nothing and state "nowhere" as a fact (ADR017).
    /// </remarks>
    [Parameter] public string? Error { get; set; }

    private bool IsKnown => !Busy && Error is null;

    private string ShownValue => Busy ? "…" : Error is null ? Value : "unknown";

    private string? ShownDetail => Busy ? null : Error is null ? Detail : "could not be read";

    private string? ShownHint => Busy ? Hint : Error ?? Hint;

    private string ValueClass => (IsKnown ? Tone : Color.Default) switch
    {
        Color.Error => "stat-figure-value stat-figure-error",
        Color.Warning => "stat-figure-value stat-figure-warning",
        _ => "stat-figure-value"
    };
}
