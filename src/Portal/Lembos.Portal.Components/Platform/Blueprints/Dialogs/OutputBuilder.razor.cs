using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Schema;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

public partial class OutputBuilder : ComponentBase
{
    [Parameter, EditorRequired] public OutputDraft Draft { get; set; } = null!;

    /// <summary>The tool this level is applied with, which decides whether outputs need a mapping.</summary>
    [Parameter] public string Tool { get; set; } = Tools.Terraform;

    [Parameter] public bool IsEnvironment { get; set; }

    /// <summary>
    /// What the level's tool declared of this output when it was last read. It is null when the output belongs to the
    /// version alone.
    /// </summary>
    [Parameter] public IToolOutputComparisonFields? Declared { get; set; }

    /// <summary>What the sheet shows above the output when the tool declares it.</summary>
    [Parameter] public string? DeclaredNote { get; set; }

    /// <summary>Whether the output's name and whether it is sensitive belong to the tool (ADR018).</summary>
    private bool ToolsName => Declared is not null;

    /// <summary>
    /// Whether the output's type and the properties it names also belong to the tool. This is so only when the tool
    /// declares a type.
    /// </summary>
    private bool ToolsType => Declared?.Declared?.TypeSchema is not null;

    /// <summary>
    /// Raised after every edit, so that the sheet that holds this builder renders again. The draft's <c>Problem()</c>
    /// enables the sheet's Add button. Without this event, the button would be worked out only once, for an empty
    /// draft, and never again.
    /// </summary>
    [Parameter] public EventCallback Changed { get; set; }

    private bool IsHelm => string.Equals(Tool, Tools.Helm, StringComparison.OrdinalIgnoreCase);

    private IReadOnlyList<(string Source, string Label, string Publisher)> Sources =>
        ContractPresentation.OutputSourcesFor(IsEnvironment, IsHelm, Draft.Source);

    /// <summary>Why the output's source is refused, when the level's tool does not take it.</summary>
    private string? SourceHelp => ContractPresentation.OutputSourceFits(Draft.Source, IsHelm) ? null
        : IsHelm ? "Helm publishes nothing itself. Read it from values.*, release.*, an object the chart installs or a secret."
        : $"{Tool} publishes its outputs itself, so an output here is one of them.";

    private string? SourceLabel(string? source) =>
        ContractPresentation.OutputSources(IsEnvironment).FirstOrDefault(entry => entry.Source == source).Label ?? source;

    private Task SourceChanged(string? source)
    {
        Draft.Source = source ?? Draft.Source;
        return Notify();
    }

    private Task Refresh()
    {
        StateHasChanged();
        return Notify();
    }

    private Task Notify() => Changed.InvokeAsync();

    private string NameOrIt => Draft.Name.Trim() is { Length: > 0 } name ? name : "it";

    private Task SensitiveChanged(bool sensitive)
    {
        Draft.Sensitive = sensitive;
        return Notify();
    }

    // ── The property cards ──

    private readonly PropertyCards _cards = new();

    private EventCallback ToggleCallback(TypeRow row) =>
        EventCallback.Factory.Create(this, () =>
        {
            if (row.Property is { } property)
                _cards.Toggle(row.Owner, property);
        });

    /// <summary>
    /// What a closed card says about its property: an object's number of properties, or a closed set's values.
    /// </summary>
    private static string? Summary(TypeRow row) => row.Property?.Type switch
    {
        { Type: SchemaTypeDraft.Object, Properties.Count: var count and > 0 } => count == 1 ? "1 property" : $"{count} properties",
        { Type: SchemaTypeDraft.OneOf, Values.Length: > 0 } closed => closed.Values,
        _ => null
    };

    private EventCallback<string?> NameChanged(SchemaPropertyDraft property) =>
        EventCallback.Factory.Create<string?>(this, name =>
        {
            property.Name = name ?? string.Empty;
            return Notify();
        });

    private EventCallback<bool> NullableCallback(SchemaTypeDraft type) =>
        EventCallback.Factory.Create<bool>(this, nullable =>
        {
            type.Nullable = nullable;
            return Notify();
        });

    private EventCallback<bool> OpenKeysCallback(SchemaTypeDraft owner) =>
        EventCallback.Factory.Create<bool>(this, open =>
        {
            owner.OpenKeys = open;
            return Notify();
        });

    /// <summary><see cref="Refresh"/> as a callback that a card's template passes on.</summary>
    private EventCallback Refreshed => EventCallback.Factory.Create(this, Refresh);

    /// <summary>Adds a property to the row's owner, and opens its card so that its name can be typed.</summary>
    private EventCallback AddCallback(TypeRow row) =>
        EventCallback.Factory.Create(this, () =>
        {
            var property = new SchemaPropertyDraft();
            row.Owner.Properties.Add(property);
            _cards.Open(row.Owner, property);
        });

    private EventCallback RemoveCallback(TypeRow row) =>
        EventCallback.Factory.Create(this, () =>
        {
            if (row.Property is { } property)
                row.Owner.Properties.Remove(property);
        });
}
