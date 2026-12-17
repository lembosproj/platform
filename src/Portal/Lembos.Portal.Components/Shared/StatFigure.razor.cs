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
    /// The one act that answers what the figure says, such as Rebuild under "torn down", drawn under the value. Only for
    /// a figure that links nowhere: a button inside a link would be two targets in one.
    /// </summary>
    [Parameter] public RenderFragment? Act { get; set; }

    /// <summary>
    /// How this figure is shown: ordinary, or needing attention.
    /// </summary>
    /// <remarks>
    /// Deliberately not the full severity scale. A band is read at a glance, and a colour code with five values is not.
    /// A reader needs to know only "is any of this a problem", and the page below tells them which kind.
    /// </remarks>
    [Parameter] public Color Tone { get; set; } = Color.Default;

    private string ValueClass => Tone switch
    {
        Color.Error => "stat-figure-value stat-figure-error",
        Color.Warning => "stat-figure-value stat-figure-warning",
        _ => "stat-figure-value"
    };
}
