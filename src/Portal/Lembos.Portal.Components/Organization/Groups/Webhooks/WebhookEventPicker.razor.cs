using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Organization.Groups.Webhooks;

public partial class WebhookEventPicker : ComponentBase
{
    /// <summary>Every type a webhook may be sent, in the catalog's order.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<IGetWebhookEventTypes_WebhookEventTypes> Catalog { get; set; } = [];

    /// <summary>The types chosen, in the catalog's order — what the command sends.</summary>
    [Parameter] public IReadOnlyList<string> Values { get; set; } = [];

    [Parameter] public EventCallback<IReadOnlyList<string>> ValuesChanged { get; set; }

    [Parameter] public bool Error { get; set; }

    [Parameter] public string? ErrorText { get; set; }

    /// <summary>The id of the refusal as it is drawn, which the field names so a screen reader reads the two together.</summary>
    [Parameter] public string? ErrorId { get; set; }

    /// <summary>
    /// Rebuilt from <see cref="Values"/> on every parameter set rather than kept as its own state, so a box cannot show
    /// one choice while its owner sends another.
    /// </summary>
    private HashSet<string> Chosen { get; set; } = new(StringComparer.Ordinal);

    protected override void OnParametersSet() => Chosen = new HashSet<string>(Values, StringComparer.Ordinal);

    /// <summary>
    /// Ticked when the family is chosen whole, empty when none of it is, half-ticked when part of it is.
    /// </summary>
    private bool? FamilyValue(IEnumerable<IGetWebhookEventTypes_WebhookEventTypes> family)
    {
        var chosen = family.Count(entry => Chosen.Contains(entry.Type));

        return chosen == 0 ? false : chosen == family.Count() ? true : null;
    }

    /// <summary>
    /// Takes the whole family, or drops it when it is already taken whole. This is decided here rather than from the
    /// box's next state. That state cycles through half-ticked, so a click on a whole family would do nothing visible.
    /// </summary>
    private EventCallback<bool?> FamilyChanged(IEnumerable<IGetWebhookEventTypes_WebhookEventTypes> family) =>
        EventCallback.Factory.Create<bool?>(this, () =>
        {
            var types = family.Select(entry => entry.Type).ToList();
            var whole = types.All(Chosen.Contains);

            return Send(whole ? Chosen.Except(types) : Chosen.Union(types));
        });

    private EventCallback<bool> TypeChanged(string type) =>
        EventCallback.Factory.Create<bool>(this, on => Send(on ? Chosen.Append(type) : Chosen.Where(chosen => chosen != type)));

    private Task Send(IEnumerable<string> chosen)
    {
        var set = chosen.ToHashSet(StringComparer.Ordinal);
        Chosen = set;

        return ValuesChanged.InvokeAsync([.. Catalog.Select(entry => entry.Type).Where(set.Contains)]);
    }
}
