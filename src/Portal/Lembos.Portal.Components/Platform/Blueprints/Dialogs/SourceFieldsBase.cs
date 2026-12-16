using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

/// <summary>
/// What the fields component of every type of source takes: the draft it edits, the sheet's refusals, and whether the
/// fields are disabled.
/// </summary>
public abstract class SourceFieldsBase<TDraft> : ComponentBase where TDraft : SourceDraft
{
    protected const string DigestHelp =
        "Optional, and the strongest pin this offers: a later fetch that resolves different bytes reports a mismatch.";

    [Parameter, EditorRequired] public TDraft Draft { get; set; } = null!;

    /// <summary>The sheet's refusals, keyed by where each field sits in its command — <c>Source.Oci.Tag</c>.</summary>
    [Parameter] public IReadOnlyDictionary<string, string[]>? Errors { get; set; }

    /// <summary>Whether the fields are disabled. They are disabled while the source is being checked.</summary>
    [Parameter] public bool Disabled { get; set; }

    /// <summary>
    /// Raised after every edit. The sheet draws its own buttons, and a change made in a child component does not draw
    /// the sheet again. Without this event, "Check and save" would stay as it was for the draft when the sheet opened.
    /// </summary>
    [Parameter] public EventCallback Changed { get; set; }

    protected Task OnChanged() => Changed.InvokeAsync();

    protected bool Refused(string field) => Errors.Has(Key(field));

    protected string? Refusal(string field) => Errors.First(Key(field));

    /// <summary>The id of the field's refusal as drawn, which the field names so a screen reader reads both.</summary>
    protected string RefusalId(string field) => Errors.IdOf(Key(field));

    private string Key(string field) => $"Source.{Draft.Type}.{field}";
}
