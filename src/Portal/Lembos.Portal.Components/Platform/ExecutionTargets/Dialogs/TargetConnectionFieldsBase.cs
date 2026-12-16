using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.ExecutionTargets.Dialogs;

/// <summary>What every type's connection fields component takes: the draft it edits and the sheet's refusals.</summary>
public abstract class TargetConnectionFieldsBase<TDraft> : ComponentBase where TDraft : TargetConnectionDraft
{
    [Parameter, EditorRequired] public TDraft Draft { get; set; } = null!;

    /// <summary>
    /// The sheet's refusals, keyed by where each field sits in its command — <c>Connection.AwsAccount.AccountId</c>.
    /// </summary>
    [Parameter] public IReadOnlyDictionary<string, string[]>? Errors { get; set; }

    /// <summary>
    /// Why the fields that name the target's place cannot change, in the server's words: what is already on it. Those
    /// fields are shown but cannot be changed. Null when they can be changed.
    /// </summary>
    [Parameter] public string? WhyPlaceIsFixed { get; set; }

    protected bool PlaceIsFixed => WhyPlaceIsFixed is not null;

    protected bool Refused(string field) => Errors.Has(Key(field));

    protected string? Refusal(string field) => Errors.First(Key(field));

    /// <summary>The id of the field's refusal as drawn, which the field names so a screen reader reads both.</summary>
    protected string RefusalId(string field) => Errors.IdOf(Key(field));

    private string Key(string field) => $"Connection.{Draft.Type}.{field}";
}
