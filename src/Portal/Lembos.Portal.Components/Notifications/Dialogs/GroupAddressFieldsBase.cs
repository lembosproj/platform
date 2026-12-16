using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Notifications.Dialogs;

/// <summary>
/// What the fields component of every type of group address takes: the draft it edits, and the sheet's refusals.
/// </summary>
public abstract class GroupAddressFieldsBase<TDraft> : ComponentBase where TDraft : GroupAddressDraft
{
    [Parameter, EditorRequired] public TDraft Draft { get; set; } = null!;

    /// <summary>
    /// The sheet's refusals, keyed by where each field sits in its command, for example
    /// <c>Address.SlackChannel.ChannelId</c>.
    /// </summary>
    [Parameter] public IReadOnlyDictionary<string, string[]>? Errors { get; set; }

    protected bool Refused(string field) => Errors.Has(Key(field));

    protected string? Refusal(string field) => Errors.First(Key(field));

    /// <summary>The id of the field's refusal as drawn, which the field names so a screen reader reads both.</summary>
    protected string RefusalId(string field) => Errors.IdOf(Key(field));

    private string Key(string field) => $"Address.{Draft.Type}.{field}";
}
