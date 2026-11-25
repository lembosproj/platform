using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared;

public partial class FilterMultiMenu : ComponentBase
{
    [Parameter, EditorRequired] public string Label { get; set; } = string.Empty;

    /// <summary>The values set. Empty for no filter.</summary>
    [Parameter] public IReadOnlyCollection<string> Values { get; set; } = [];

    [Parameter] public EventCallback<IReadOnlyList<string>> ValuesChanged { get; set; }

    /// <summary>Each choice: the value the query takes, and the words the reader sees.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<(string Value, string Text)> Options { get; set; } = [];

    /// <summary>What the field says with nothing set.</summary>
    [Parameter] public string AnyText { get; set; } = "Any";

    /// <summary>
    /// The options, and any value set that they do not hold, so a value from a link is shown and can be unticked
    /// rather than narrowing the list unseen.
    /// </summary>
    private IEnumerable<(string Value, string Text)> Choices =>
        Options.Concat(Values.Where(value => Options.All(option => option.Value != value)).Select(value => (value, value)));

    private string Summary(IReadOnlyList<string?>? values) =>
        values?.Count switch
        {
            0 => AnyText,
            1 => TextOf(values[0] ?? string.Empty),
            _ => $"{values?.Count} chosen"
        };

    private string TextOf(string value) => Options.FirstOrDefault(option => option.Value == value).Text ?? value;

    private Task ChangedAsync(IEnumerable<string?>? values) =>
        ValuesChanged.InvokeAsync([.. (values ?? []).OfType<string>()]);
}
