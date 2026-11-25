using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Schema;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

/// <summary>
/// One input as the flat editor holds it while a row is open: what the row stores, and where the input, or each of its
/// members, comes from.
/// </summary>
/// <remarks>
/// An input is bound whole or member by member, never both. The server refuses the mix. So a member's provider and
/// answer are offered only while the input's own provider and answer say nothing.
/// <para>
/// The module's default is one JSON value for the whole input, as the server stores it. An object's default is edited
/// member by member, beside each member, as the read view shows it. It is written back as one object.
/// </para>
/// </remarks>
public sealed class InputDraft
{
    /// <summary>
    /// The name that the input had when it was opened, or null for an input that is being added. A save names the input
    /// by it, because the draft may rename the input.
    /// </summary>
    public string? OpenedAs { get; init; }

    public string Name { get; set; } = string.Empty;

    public bool Required { get; set; }

    public string? Description { get; set; }

    public SchemaTypeDraft Type { get; set; } = new();

    public string? DeclaredDefault { get; set; }

    /// <summary>Who answers what the author adds, until the author chooses otherwise.</summary>
    /// <seealso cref="ContractPresentation.NewcomerFor"/>
    public string Newcomer { get; private init; } = ContractPresentation.Spec;

    /// <summary>Where the whole input comes from.</summary>
    public BindingDraft Whole { get; set; } = new() { Shape = BindingDraft.None, Provider = ContractPresentation.Spec };

    /// <summary>Where a member comes from, by dotted path.</summary>
    public Dictionary<string, BindingDraft> Members { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// A member's default as typed, while it is not JSON yet. It is kept so that a half-written value is not lost.
    /// </summary>
    private readonly Dictionary<string, string> _typedDefaults = new(StringComparer.Ordinal);

    /// <summary>
    /// A property's path before its name was emptied, by its key. What the property held is still at that path.
    /// </summary>
    private readonly Dictionary<Guid, string> _heldAt = [];

    public bool BindsWhole => Whole.IsDeclared;

    /// <summary>
    /// Whether the default is spread over the type's members. This is so for an object that names its members.
    /// </summary>
    public bool SpreadsDefault => Type is { Type: SchemaTypeDraft.Object, Properties.Count: > 0 };

    /// <summary>
    /// Whether the members, not the object, say where the input comes from. This is so for an object that names its
    /// members, unless the blueprint answers it whole, which no member could do instead.
    /// </summary>
    public bool BoundPerMember => SpreadsDefault && !Whole.IsFilled;

    /// <summary>
    /// Moves a side named for the whole object onto each named leaf member that says nothing yet, so that the object
    /// row names no side of its own. Every member comes from the spec until the author chooses otherwise.
    /// </summary>
    public void Spread()
    {
        if (!BoundPerMember || Whole.Provider.Length == 0)
            return;

        foreach (var path in LeafPaths())
        {
            if (MemberAt(path) is { IsDeclared: false } member)
                member.Provider = Whole.Provider;
        }

        Whole = new BindingDraft { Shape = BindingDraft.None };
    }

    /// <summary>
    /// The named members that a value sits at. These are not objects whose own members take the values, and not a
    /// list's items.
    /// </summary>
    private IEnumerable<string> LeafPaths() =>
        Tree()
            .Where(row => row is { Answerable: true, Property: { Type: not { Type: SchemaTypeDraft.Object, Properties.Count: > 0 } } property }
                          && property.Name.Trim().Length > 0)
            .Select(row => row.Path);

    /// <summary>The default at a member, as JSON, or null when the default says nothing there.</summary>
    public string? DefaultAt(string path)
    {
        if (_typedDefaults.TryGetValue(path, out var typed))
            return typed;

        var node = Parse(DeclaredDefault);

        foreach (var segment in path.Split('.'))
            node = (node as JsonObject)?[segment];

        return node?.ToJsonString();
    }

    /// <summary>
    /// Sets the default at a member, and builds the objects above it. An empty value removes the member.
    /// </summary>
    public void SetDefaultAt(string path, string? json)
    {
        if (!string.IsNullOrWhiteSpace(json) && Parse(json) is null)
        {
            _typedDefaults[path] = json;
            return;
        }

        _typedDefaults.Remove(path);

        var root = Parse(DeclaredDefault) as JsonObject ?? [];
        var segments = path.Split('.');
        var owner = root;

        foreach (var segment in segments[..^1])
        {
            if (owner[segment] is not JsonObject next)
                owner[segment] = next = [];

            owner = next;
        }

        if (string.IsNullOrWhiteSpace(json))
            owner.Remove(segments[^1]);
        else
            owner[segments[^1]] = Parse(json);

        DeclaredDefault = root.Count == 0 ? null : root.ToJsonString();
    }

    /// <summary>
    /// Renames a member and carries what its path held — its provider, its answer, its default, and those of every
    /// member below it — to the new path.
    /// </summary>
    /// <remarks>
    /// The name changes with every keystroke. Without this, a name that is emptied while it is retyped would drop
    /// everything it held. So while the name is empty, what it held stays where it was. It moves once there is a name
    /// to move it to. When a sibling already holds the new name, nothing is moved over what the sibling holds.
    /// </remarks>
    public void Rename(TypeRow row, string? name)
    {
        if (row.Property is not { } property)
            return;

        var from = _heldAt.GetValueOrDefault(property.Key, row.Path);
        property.Name = name ?? string.Empty;

        var trimmed = property.Name.Trim();

        if (trimmed.Length == 0)
        {
            _heldAt[property.Key] = from;
            return;
        }

        _heldAt.Remove(property.Key);

        var to = row.ParentPath.Length == 0 ? trimmed : $"{row.ParentPath}.{trimmed}";

        // A property added a moment ago had no name, so its path is its parent's: there is nothing yet to carry, and
        // a member named for the first time is the newcomer's until said otherwise.
        if (from.Length == 0 || from.EndsWith('.') || from == row.ParentPath)
        {
            if (BoundPerMember
                && property.Type is not { Type: SchemaTypeDraft.Object, Properties.Count: > 0 }
                && MemberAt(to) is { IsDeclared: false } named)
            {
                named.Provider = Newcomer;
            }

            return;
        }

        if (from != to)
            MovePath(from, to);
    }

    private void MovePath(string from, string to)
    {
        bool At(string path) => path == from || path.StartsWith($"{from}.", StringComparison.Ordinal);
        string Moved(string path) => to + path[from.Length..];

        if (Members.TryGetValue(to, out var taken) && taken.IsDeclared)
            return;

        foreach (var (path, binding) in Members.Where(member => At(member.Key)).ToList())
        {
            Members.Remove(path);
            binding.Path = Moved(path);
            Members[binding.Path] = binding;
        }

        foreach (var (path, typed) in _typedDefaults.Where(entry => At(entry.Key)).ToList())
        {
            _typedDefaults.Remove(path);
            _typedDefaults[Moved(path)] = typed;
        }

        foreach (var (path, limits) in _limits.Where(entry => At(entry.Key)).ToList())
        {
            _limits.Remove(path);
            _limits[Moved(path)] = limits;
        }

        if (DefaultAt(from) is { } value && DefaultAt(to) is null)
        {
            SetDefaultAt(from, null);
            SetDefaultAt(to, value);
        }
    }

    private static JsonNode? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public bool BindsMembers => Members.Values.Any(member => member.IsDeclared);

    // ── What the blueprint narrows each place to (ADR014) ──

    /// <summary>
    /// The limits as typed, by place and then by keyword. The place is empty for the input, a member's path for a
    /// member, and <c>[]</c> for items.
    /// </summary>
    private readonly Dictionary<string, Dictionary<string, string>> _limits = new(StringComparer.Ordinal);

    /// <summary>
    /// The limits typed at one place, by keyword (<c>MaxLength</c>…). They are created empty the first time they are
    /// asked for.
    /// </summary>
    public Dictionary<string, string> LimitsAt(string path)
    {
        if (!_limits.TryGetValue(path, out var limits))
            _limits[path] = limits = new Dictionary<string, string>(StringComparer.Ordinal);

        return limits;
    }

    /// <summary>
    /// The limits as a save sends them: every keyword that has a value, as JSON. A limit is sent only at a place that
    /// the type still has, and only when the type at that place takes the keyword. So a limit typed before the type
    /// changed is not sent, and the server does not refuse it.
    /// </summary>
    public IReadOnlyList<InputLimitInput> LimitInputs()
    {
        var places = new Dictionary<string, SchemaTypeDraft>(StringComparer.Ordinal) { [string.Empty] = Type };

        if (Type is { Type: SchemaTypeDraft.List, Items: { } items })
            places["[]"] = items;

        foreach (var row in Tree())
        {
            if (row.Property is { } property)
                places[row.Path] = property.Type;
        }

        return
        [
            .. _limits.Where(place => places.ContainsKey(place.Key)).SelectMany(place => place.Value
                .Where(limit => !string.IsNullOrWhiteSpace(limit.Value)
                                && LimitValues.KeywordsFor(places[place.Key].Type).Contains(limit.Key))
                .Select(limit => new InputLimitInput
                {
                    Path = place.Key, Keyword = limit.Key, Value = LimitValues.ToJson(limit.Key, limit.Value)
                }))
        ];
    }

    /// <summary>An input being added to a blueprint of <paramref name="blueprintType"/>.</summary>
    public static InputDraft New(string blueprintType)
    {
        var newcomer = ContractPresentation.NewcomerFor(blueprintType);
        return new InputDraft
        {
            Newcomer = newcomer,
            Whole = new BindingDraft { Shape = BindingDraft.None, Provider = newcomer }
        };
    }

    public static InputDraft From(IInputDefinitionFields input, string? blueprintType = null)
    {
        var draft = new InputDraft
        {
            Newcomer = blueprintType is null ? ContractPresentation.Spec : ContractPresentation.NewcomerFor(blueprintType),
            OpenedAs = input.Name,
            Name = input.Name,
            Required = input.Required,
            Description = input.Description,
            Type = SchemaTypeDraft.From(input.TypeSchema),
            DeclaredDefault = input.DeclaredDefault,
            Whole = new BindingDraft { Shape = BindingDraft.None }
        };

        foreach (var binding in input.Bindings)
        {
            if (binding.Path.Length == 0)
                draft.Whole = BindingDraft.From(binding);
            else
                draft.Members[binding.Path] = BindingDraft.From(binding);
        }

        foreach (var limit in input.Limits)
            draft.LimitsAt(limit.Path)[limit.Keyword] = LimitValues.ToText(limit.Keyword, limit.Value);

        return draft;
    }

    /// <summary>Where a member comes from, created empty the first time it is asked for.</summary>
    public BindingDraft MemberAt(string path)
    {
        if (!Members.TryGetValue(path, out var binding))
            Members[path] = binding = new BindingDraft { Path = path, Shape = BindingDraft.None };

        return binding;
    }

    public IReadOnlyList<InputBindingInput> Bindings() =>
        BindsWhole
            ? [Whole.ToInput(string.Empty)]
            : [.. Members.Where(member => member.Value.IsDeclared)
                .OrderBy(member => member.Key, StringComparer.Ordinal)
                .Select(member => member.Value.ToInput(member.Key))];

    /// <summary>What the row can already see that the server would refuse.</summary>
    public string? Problem() =>
        string.IsNullOrWhiteSpace(Name) ? "An input needs a name."
        : Type.Problem() is { } type ? type
        : Bindings().Count == 0
            ? $"'{Name.Trim()}': name who provides it or its members, give a value, or both."
        : _typedDefaults.Keys.FirstOrDefault() is { } malformed
            ? $"'{Name.Trim()}.{malformed}': the default is not JSON — a string is quoted."
        : _limits.SelectMany(place => place.Value.Select(limit => (place.Key, limit.Key, limit.Value)))
            .Select(limit => LimitValues.Problem(limit.Item2, limit.Item3) is { } problem
                ? $"'{(limit.Item1.Length == 0 ? Name.Trim() : $"{Name.Trim()}.{limit.Item1}")}': {problem}"
                : null)
            .FirstOrDefault(problem => problem is not null);

    /// <summary>
    /// The rows that the editor shows below the input: each property of its type, depth first, with an add row at the
    /// end of every object. This is the type's tree, as the read view shows it.
    /// </summary>
    public IReadOnlyList<TypeRow> Tree()
    {
        var rows = new List<TypeRow>();
        Walk(Type, string.Empty, 1, rows);
        return rows;
    }

    private static void Walk(SchemaTypeDraft type, string path, int depth, List<TypeRow> rows)
    {
        // Past this the nesting costs more than the JSON it replaces, which the JSON kind is for.
        if (depth > 4)
            return;

        if (type is { Type: SchemaTypeDraft.List, Items: { Type: SchemaTypeDraft.Object } items })
        {
            Walk(items, path.Length == 0 ? "[]" : $"{path}.[]", depth, rows);
            return;
        }

        if (type.Type != SchemaTypeDraft.Object)
            return;

        foreach (var property in type.Properties)
        {
            var name = property.Name.Trim();
            var memberPath = path.Length == 0 ? name : $"{path}.{name}";

            rows.Add(new TypeRow(depth, memberPath, type, property, path));
            Walk(property.Type, memberPath, depth + 1, rows);
        }

        rows.Add(new TypeRow(depth, path, type, Property: null, path));
    }
}

/// <summary>
/// One row of a type being edited: a property, or, with no property, the row that adds a property to its owner.
/// </summary>
/// <param name="Path">
/// The member's dotted path. Under a list's items it contains <c>[]</c>, which nothing answers.
/// </param>
/// <param name="ParentPath">The path of the object it is a member of. It is empty for the input's own members.</param>
public sealed record TypeRow(int Depth, string Path, SchemaTypeDraft Owner, SchemaPropertyDraft? Property, string ParentPath = "")
{
    /// <summary>What the row that adds a property to <see cref="Owner"/> says: where the property goes.</summary>
    public string AddLabel =>
        Path.Length == 0 ? "Add property"
        : Path.EndsWith("[]", StringComparison.Ordinal)
            ? Path.Length == 2 ? "Add property to each item" : $"Add property to each item of {Path[..^3]}"
            : $"Add property to {Path}";

    /// <summary>Whether the blueprint may answer here: a member of the input itself, not of a list's items.</summary>
    public bool Answerable => Property is not null && !Path.Contains("[]", StringComparison.Ordinal);
}
