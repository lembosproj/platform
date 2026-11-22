using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Schema;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

public partial class InputBuilder : ComponentBase
{
    [Parameter, EditorRequired] public InputDraft Draft { get; set; } = null!;

    [Parameter] public IReadOnlyList<IGetValueVocabulary_ValueVocabulary> Vocabulary { get; set; } = [];

    [Parameter, EditorRequired] public string BlueprintType { get; set; } = string.Empty;

    /// <summary>The tool that the level is applied with. The types are offered in that tool's words.</summary>
    [Parameter] public string? Tool { get; set; }

    private IReadOnlyList<(string Type, string Label)> Kinds => SchemaTypeDraft.KindsFor(Tool);

    /// <summary>
    /// What the level's tool declared of this input when it was last read. It is null when the input belongs to the
    /// version alone.
    /// </summary>
    [Parameter] public IToolInputComparisonFields? Declared { get; set; }

    /// <summary>What the sheet shows above the input when the tool declares it.</summary>
    [Parameter] public string? DeclaredNote { get; set; }

    /// <summary>
    /// Whether the input's name, whether it is required, and its default belong to the tool (ADR018).
    /// </summary>
    private bool ToolsName => Declared is not null;

    /// <summary>
    /// Whether the input's type and the properties it names also belong to the tool. This is so only when the tool
    /// declares a type.
    /// </summary>
    private bool ToolsType => Declared?.Declared?.TypeSchema is not null;

    private static string RequiredWord(bool required) => required ? "required" : "optional";

    /// <summary>
    /// Raised after every edit, so that the sheet that holds this builder renders again. The draft's <c>Problem()</c>
    /// enables the sheet's Add button. Without this event, the button would be worked out only once, for an empty
    /// draft, and no input could be added.
    /// </summary>
    [Parameter] public EventCallback Changed { get; set; }

    private Task Notify() => Changed.InvokeAsync();

    /// <summary>Whether an object with properties is answered whole rather than a property at a time.</summary>
    private bool _whole;

    /// <summary>
    /// What the properties held before the object was answered whole. They come back if the object is answered per
    /// property again.
    /// </summary>
    private Dictionary<string, BindingDraft> _members = [];

    private string NameOrIt => Draft.Name.Trim() is { Length: > 0 } name ? name : "it";


    private string? MemberDisabledReason(string path) =>
        Draft.BindsWhole ? "The input is bound whole."
        : UnderBoundMember(path) ? "Bound whole, above."
        : null;

    /// <summary>
    /// Whether a member above <paramref name="path"/> is bound whole. That binding includes this member too.
    /// </summary>
    private bool UnderBoundMember(string path) =>
        Draft.Members.Any(member => member.Value.IsDeclared
                                    && path.StartsWith($"{member.Key}.", StringComparison.Ordinal));

    /// <summary>
    /// Members that the type does not describe but that something binds. They are shown so that none is sent unseen.
    /// </summary>
    private IEnumerable<KeyValuePair<string, BindingDraft>> Undescribed
    {
        get
        {
            var described = Draft.Tree().Where(row => row.Property is not null).Select(row => row.Path)
                .ToHashSet(StringComparer.Ordinal);

            return Draft.Members
                .Where(member => member.Value.IsDeclared && !described.Contains(member.Key))
                .OrderBy(member => member.Key, StringComparer.Ordinal);
        }
    }

    // An object answered per property names no side of its own: whatever it named moves onto them (InputDraft.Spread).
    protected override void OnInitialized()
    {
        Draft.Spread();
        _whole = Draft.SpreadsDefault && Draft.BindsWhole;
    }

    private Task Refresh()
    {
        if (!_whole)
            Draft.Spread();

        StateHasChanged();
        return Notify();
    }

    private Task WholeChanged(bool whole)
    {
        if (whole == _whole)
            return Task.CompletedTask;

        _whole = whole;

        if (whole)
        {
            // One side for the object: the one its properties share, or the spec's where they differ.
            var declared = Draft.Members.Where(member => member.Value.IsDeclared).ToList();
            var provider = ContractPresentation.Uniform(declared.Select(member => member.Value.Provider)) ?? ContractPresentation.Spec;

            _members = declared.ToDictionary(member => member.Key, member => member.Value, StringComparer.Ordinal);
            Draft.Members.Clear();
            Draft.Whole = new BindingDraft { Shape = BindingDraft.None, Provider = provider };
            return Notify();
        }

        var side = Draft.Whole.Provider;
        Draft.Whole = new BindingDraft { Shape = BindingDraft.None, Provider = _members.Count > 0 ? string.Empty : side };

        foreach (var (path, binding) in _members)
            Draft.Members[path] = binding;

        _members = [];
        Draft.Spread();
        return Notify();
    }

    /// <summary>
    /// Whether a property says where it comes from. A leaf does, because an object with members of its own leaves that
    /// to its members. A property that is already bound whole does too, so that nothing written is hidden.
    /// </summary>
    private bool Bindable(TypeRow row) =>
        row.Answerable
        && (row.Property is { Type: not { Type: SchemaTypeDraft.Object, Properties.Count: > 0 } }
            || Draft.Members.GetValueOrDefault(row.Path) is { IsDeclared: true });

    /// <summary>
    /// Whether a property takes its own default. It must be a member of the input's spread default, not of a list's
    /// items. It must not be an object whose own members take their defaults below it.
    /// </summary>
    private bool DefaultsHere(TypeRow row) =>
        Draft.SpreadsDefault && row is { Answerable: true, Property.Type: not { Type: SchemaTypeDraft.Object, Properties.Count: > 0 } };

    // ── The property cards ──

    private readonly PropertyCards _cards = new();

    private EventCallback ToggleCallback(TypeRow row) =>
        EventCallback.Factory.Create(this, () =>
        {
            if (row.Property is { } property)
                _cards.Toggle(row.Owner, property);
        });

    /// <summary>
    /// What a closed card says about the limits of its property. An object shows its number of properties. A closed
    /// set shows its values. Anything else shows what the blueprint narrows it to. It is null when nothing limits it.
    /// </summary>
    private string? Summary(TypeRow row) => row.Property?.Type switch
    {
        { Type: SchemaTypeDraft.Object, Properties.Count: var count and > 0 } => count == 1 ? "1 property" : $"{count} properties",
        { Type: SchemaTypeDraft.OneOf, Values.Length: > 0 } closed => closed.Values,
        _ => LimitWords.Of(Draft.LimitsAt(row.Path)
            .Where(limit => !string.IsNullOrWhiteSpace(limit.Value))
            .ToDictionary(limit => limit.Key, limit => LimitValues.ToJson(limit.Key, limit.Value)))
    };

    private Task RequiredChanged(bool required)
    {
        Draft.Required = required;
        return Notify();
    }

    private EventCallback<bool> RequiredCallback(SchemaPropertyDraft property) =>
        EventCallback.Factory.Create<bool>(this, required =>
        {
            property.Required = required;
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

    /// <summary>
    /// Renames a member as its name is typed. What its old path held moves with it (<see cref="InputDraft.Rename"/>).
    /// </summary>
    private EventCallback<string?> NameChanged(TypeRow row) =>
        EventCallback.Factory.Create<string?>(this, name =>
        {
            Draft.Rename(row, name);
            return Notify();
        });

    private EventCallback<string?> DefaultChanged(string path) =>
        EventCallback.Factory.Create<string?>(this, json =>
        {
            Draft.SetDefaultAt(path, json);
            return Notify();
        });

    /// <summary>Adds a property to the row's owner, and opens its card so that its name can be typed.</summary>
    private EventCallback AddCallback(TypeRow row) =>
        EventCallback.Factory.Create(this, () =>
        {
            var property = new SchemaPropertyDraft();
            row.Owner.Properties.Add(property);
            _cards.Open(row.Owner, property);
            return Notify();
        });

    private EventCallback RemoveCallback(TypeRow row) =>
        EventCallback.Factory.Create(this, () =>
        {
            if (row.Property is { } property)
                row.Owner.Properties.Remove(property);

            Draft.Members.Remove(row.Path);

            if (Draft.DefaultAt(row.Path) is not null)
                Draft.SetDefaultAt(row.Path, null);

            return Notify();
        });

    private EventCallback ForgetCallback(string path) =>
        EventCallback.Factory.Create(this, () =>
        {
            Draft.Members.Remove(path);
            return Notify();
        });
}
