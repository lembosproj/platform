using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Contract;
using Lembos.Portal.Components.Shared.Schema;
using Lembos.Portal.Components.Shared.Values;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Workspace.Specs.Dialogs;

public partial class EditSpecInput : SpecDraftSheet
{
    [Parameter, EditorRequired] public string InputName { get; set; } = string.Empty;

    /// <summary>The layer edited, by its key — <c>common</c>, an environment's id, or <c>id/slot</c>.</summary>
    [Parameter] public string LayerKey { get; set; } = "common";

    private const string Merge = "Merge";
    private const string Override = "Override";

    // ── What is being written ──

    private readonly Dictionary<string, Answer> _props = new(StringComparer.Ordinal);
    private List<ListItem> _items = [];
    private List<MapEntry> _entries = [];

    /// <summary>A plain input's answer, or a list's answer when the list is read whole from a dependency.</summary>
    private Answer _whole = new();

    /// <summary>
    /// How a list is answered here: left to the layers above, given its items, or read whole from a dependency.
    /// </summary>
    private string _listMode = Answer.Unset;

    /// <summary>
    /// Whether an object or a map is answered whole, read from a dependency or a secret in a vault, rather than written
    /// a part at a time.
    /// </summary>
    private bool _readsWhole;

    /// <summary>The radio's word for an object or a map written a part at a time.</summary>
    private const string ByParts = "parts";

    private string _ruleMode = Merge;
    private string? _ruleKey;

    private SpecLayer Layer => SpecLayer.Parse(LayerKey);

    private string LayerName => Layer.IsCommon ? "Every environment" : Layer.Label(EnvironmentName);

    // ── What the sheet edits: an input, or a collection nested in one ──
    //
    // A collection that is a property of an object (`ingress.annotations`) merges or is replaced on its own, so it is
    // edited on its own: the sheet's place is a path, the input its root, the type the property's.

    /// <summary>The input the sheet's place is in.</summary>
    private string RootName => RootOf(InputName);

    /// <summary>
    /// Where the place is in its input: empty for the whole input, <c>annotations</c> in <c>ingress</c>.
    /// </summary>
    private string MemberPath => InputName.Length > RootName.Length ? InputName[(RootName.Length + 1)..] : string.Empty;

    /// <summary>
    /// The input as the blueprint version it is built against declares it. Null when that version does not declare it,
    /// or does not let the spec provide it.
    /// </summary>
    private IInputDefinitionFields? Input =>
        SpecVersionsTab.TakenBy(BuiltAgainst).FirstOrDefault(input =>
            input.Name == RootName && input.Providers.Contains("Spec"));

    /// <summary>The place's type pruned to what the spec provides — what this side may write.</summary>
    private JsonSchemaNode? Side => Input is { } input
        ? Descend(JsonSchemaNode.Parse(SideSchema.For(input.CheckedTypeSchema, [.. input.Bindings.Select(binding => (binding.Path, binding.Provider))], "Spec")), MemberPath)
        : null;

    /// <summary>
    /// The place's whole type: every member, both those this side may set and those the blueprint answers.
    /// </summary>
    private JsonSchemaNode? Whole => Input is { } input ? Descend(JsonSchemaNode.Parse(input.CheckedTypeSchema), MemberPath) : null;

    private static JsonSchemaNode? Descend(JsonSchemaNode? node, string path)
    {
        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
            node = node?.Properties.FirstOrDefault(member => member.Key == segment).Value;

        return node;
    }

    private bool IsObject => Side is { Type: JsonSchemaType.Object, Properties.Count: > 0 };

    /// <summary>
    /// An object's members that are collections. Each is edited on its own row, because each merges or is replaced on
    /// its own. The object's sheet reads them and does not change them.
    /// </summary>
    private IReadOnlySet<string> NestedCollections =>
        IsObject
            ? Side!.Properties.Where(member => member.Value.Type is JsonSchemaType.Map or JsonSchemaType.Array)
                .Select(member => member.Key).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

    private IReadOnlySet<string> EditableMembers =>
        Side?.Properties.Select(member => member.Key).Where(member => !NestedCollections.Contains(member)).ToHashSet(StringComparer.Ordinal) ?? [];

    // ── What a layer writes at the place ──

    private IInputValueFields? OwnIn(IReadOnlyList<IInputValueFields> values) =>
        values.FirstOrDefault(value => value.Name == InputName);

    /// <summary>
    /// What a layer writes at the place as a literal: its own value, else the part of a value written whole around it,
    /// such as <c>annotations</c> inside <c>ingress</c>.
    /// </summary>
    private JsonNode? WrittenIn(IReadOnlyList<IInputValueFields> values) =>
        OwnIn(values) is { } own
            ? Answer.Parse(own.LiteralJson())
            : values.Where(value => value.LiteralJson() is not null && InputName.StartsWith(value.Name + ".", StringComparison.Ordinal))
                .Select(value => JsonAt(Answer.Parse(value.LiteralJson()), InputName[(value.Name.Length + 1)..]))
                .FirstOrDefault(node => node is not null);

    private static JsonNode? JsonAt(JsonNode? node, string path)
    {
        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
            node = node is JsonObject fields ? fields[segment] : null;

        return node;
    }

    private static bool IsUnder(string name, string path) =>
        name == path || name.StartsWith(path + ".", StringComparison.Ordinal) || name.StartsWith(path + "[", StringComparison.Ordinal);

    private JsonSchemaNode? ItemSchema => Side is { Type: JsonSchemaType.Array, Items: { } items } ? items : null;

    /// <summary>
    /// A map's value type, which every entry has, or any type when the map names none. Null for anything that is not a
    /// map.
    /// </summary>
    private JsonSchemaNode? EntrySchema => Side is { Type: JsonSchemaType.Map } map ? map.Items ?? JsonSchemaNode.Parse(null) : null;

    private bool IsListOfObjects => ItemSchema is { Type: JsonSchemaType.Object, Properties.Count: > 0 };

    /// <summary>
    /// Whether a layer below Common chooses how this input lies over the one above. It chooses only where the choice
    /// changes something: whether a map's entries, or a list's items once the layer writes some, are merged or
    /// replaced. An object has no such choice. What a layer leaves unset is always what the layer above gives, so its
    /// members always merge.
    /// </summary>
    private bool HasRule => !Layer.IsCommon && (EntrySchema is not null || ItemSchema is not null && _listMode == Answer.Value);

    private bool Merges => HasRule && _ruleMode == Merge;

    /// <summary>
    /// What leaving a member unset is called: the default on Common, what the layer above gives below it.
    /// </summary>
    private string UnsetLabel => Layer.IsCommon ? "Default" : "Inherit";

    /// <summary>
    /// A resource reads no dependency, and a component that declares none has nothing that a reference could name.
    /// </summary>
    private IReadOnlyList<AnswerTarget> AnswerTargets =>
        IsResource
            ? []
            : [.. Targets.Select(target => new AnswerTarget(
                AnswerTarget.KeyOf(target.TargetType, target.TargetId),
                target.QualifiedName,
                target.Outputs is { Count: > 0 } outputs ? [.. outputs.Select(output => new AnswerOutput(output.Name, output.TypeSchema))] : null,
                target.OutputKeys))];

    /// <summary>Whether a dependency publishes something the list could be read whole from.</summary>
    private bool ListMayRead => AnswerTargets.Any(target => target.Offers(Side?.RawJson)) || _listMode == Answer.Dependency;

    /// <summary>Whether a dependency publishes something the whole object or map could be read from.</summary>
    private bool WholeMayRead =>
        AnswerTargets.Any(target => target.Offers(Side?.RawJson)) || _readsWhole && _whole.Mode == Answer.Dependency;

    /// <summary>
    /// How an object or a map is answered: a part at a time, read whole from a dependency, or a secret.
    /// </summary>
    private string WholeMode => _readsWhole ? _whole.Mode : ByParts;

    private void WholeModeChanged(string? mode)
    {
        _readsWhole = mode is Answer.Dependency or Answer.Secret;

        if (mode == Answer.Secret)
        {
            _whole.Mode = Answer.Secret;
        }
        else if (mode == Answer.Dependency)
        {
            _whole.Mode = Answer.Dependency;

            if (_whole.Target is null && AnswerTargets.FirstOrDefault(target => target.Offers(Side?.RawJson)) is { } first)
            {
                _whole.Target = first.Key;
                _whole.Output = first.OutputsFor(Side?.RawJson).FirstOrDefault();
            }
        }
    }

    private IReadOnlyList<ContractRow> Tree => Input is { } input ? ContractTree.Of(input) : [];

    /// <summary>
    /// Whether this layer says anything about the input: about the whole input, about a part, or about how it lies over
    /// the layer above.
    /// </summary>
    private bool AnySupplied =>
        Version is { } version
        && (Layer.ValuesIn(version).Any(value => IsUnder(value.Name, InputName))
            || MemberPath.Length > 0 && WrittenIn(Layer.ValuesIn(version)) is not null
            || Layer.RuleFor(version, InputName) is not null);

    private static string RootOf(string name)
    {
        var end = name.IndexOfAny(['.', '[']);
        return end < 0 ? name : name[..end];
    }

    // ── What the layer above reads ──
    //
    // Asked of the server, which layers the values as a placement would read them: what a layer stores is only its
    // differences, so the layer above is never just its own values — it is everything above it, merged.

    private IReadOnlyList<(string Layer, IInputValueFields Value)> _above = [];

    private IReadOnlyList<IInputValueFields> AboveValues => [.. _above.Select(pair => pair.Value)];

    /// <summary>Where a value read from above comes from, as its source line says it.</summary>
    private ValueSource From(string name) =>
        new(ValueSource.Inherited,
            _above.FirstOrDefault(pair => pair.Value.Name == name).Layer is "Environment" && Layer.Above is { } above
                ? above.Label(EnvironmentName)
                : "Common");

    protected override async Task OnInitializedAsync()
    {
        await base.OnInitializedAsync();

        if (Version is not { } version || !Loaded)
            return;

        if (Layer is { EnvironmentId: { } environmentId, SlotName: not null })
        {
            var result = await Orchestrator.GetSpecVersionValues.ExecuteAsync(SpecId, version.Id, environmentId, null);
            _above = [.. (result.Data?.InstanceSpecVersionValues?.Values ?? []).Select(value => (value.Layer, (IInputValueFields)value.Value))];
        }
        else if (!Layer.IsCommon)
        {
            _above = [.. version.InputValues.Select(value => ("Common", value))];
        }

        Prepare(version);
    }

    /// <summary>Fills the sheet from the draft and what the layer above reads — once both are known.</summary>
    private void Prepare(ISpecVersionFields version)
    {
        var values = Layer.ValuesIn(version);
        var own = OwnIn(values);
        var ownJson = WrittenIn(values);
        var rule = Layer.RuleFor(version, InputName);

        // Merged unless the layer says otherwise: it starts from what the layer above gives and changes only what differs.
        _ruleMode = rule?.Mode ?? Merge;
        _ruleKey = rule?.Key ?? ItemSchema?.Properties.FirstOrDefault().Key;

        if ((IsObject || EntrySchema is not null) && own is { Expression: not ILiteralExpressionFields })
        {
            // Answered whole — from a dependency, or a secret: the object or map is that, not parts written here.
            _readsWhole = true;
            _whole = Answer.Of(own);
        }

        if (IsObject)
        {
            foreach (var name in EditableMembers)
            {
                _props[name] = values.FirstOrDefault(value => value.Name == $"{InputName}.{name}") is { } member
                    ? Answer.Of(member)
                    : ownJson is JsonObject fields && fields[name] is { } part
                        ? Answer.OfJson(part)
                        : new Answer();
            }
        }
        else if (ItemSchema is { } itemSchema)
        {
            if (own is { Expression: not ILiteralExpressionFields })
            {
                _listMode = Answer.Dependency;
                _whole = Answer.Of(own);
            }
            else if (own is not null || ownJson is JsonArray)
            {
                _listMode = Answer.Value;
                var written = own is not null ? ListItem.Read(values, InputName, itemSchema) : ListItem.FromJson(ownJson!.ToJsonString(), itemSchema);
                _items = Merges ? Folded(written) : written;

                // What the layer already says is the author's: switching the rule keeps it rather than starting again.
                _seed = "\0";
            }
            else
            {
                // A list is its items. Common's are its own — none, and the blueprint's default stands; a layer below
                // starts from the list above, carried over, and saves only what it changes.
                _listMode = Answer.Value;

                if (!Layer.IsCommon)
                    Seed();
            }
        }
        else if (EntrySchema is not null)
        {
            // Below Common the map above is carried over — each entry inherited to merge over, copied to override — and
            // what this layer writes laid on it.
            var written = MapEntry.Read(values, InputName, EntrySchema);

            if (written.Count == 0 && ownJson is JsonObject whole)
                written = [.. whole.Select(entry => MapEntry.OfJson(entry.Key, entry.Value, EntrySchema))];

            if (Layer.IsCommon || (own is not null || ownJson is not null) && !Merges)
            {
                _entries = written;
            }
            else
            {
                SeedEntries();
                _entries = [
                    .. _entries.Select(entry => written.FirstOrDefault(own => own.Key == entry.Key) ?? entry),
                    .. written.Where(entry => !AboveEntries.ContainsKey(entry.Key))
                ];

                if (written.Count > 0)
                    _seed = "\0";
            }
        }
        else
        {
            _whole = Answer.Of(own);
        }
    }

    // ── What stands where nothing is written ──

    /// <summary>
    /// What a member reads while this layer says nothing about it: the value from the nearest layer above that sets it,
    /// else what the blueprint leaves standing there. Each comes with where it comes from.
    /// </summary>
    private Standing MemberStanding(string member)
    {
        if (AboveValues.FirstOrDefault(value => value.Name == $"{InputName}.{member}") is { } set)
            return Read(Answer.Of(set), From(set.Name));

        if (WrittenIn(AboveValues) is JsonObject whole && whole[member] is { } part)
            return new Standing(part.ToJsonString(), null, From(InputName));

        return BlueprintAt(member);
    }

    /// <summary>
    /// What the whole input reads while this layer says nothing: the layers above, else the blueprint.
    /// </summary>
    private Standing WholeStanding(bool fromAbove = true)
    {
        if (fromAbove && OwnIn(AboveValues) is { } set)
            return Read(Answer.Of(set), From(set.Name));

        if (fromAbove && WrittenIn(AboveValues) is { } part)
            return Read(Answer.OfJson(part), From(InputName));

        return BlueprintAt(string.Empty);
    }

    /// <summary>A value as it stands — a list counted too, its items drawn below the count.</summary>
    private Standing Read(Answer answer, ValueSource from) =>
        answer.Mode != Answer.Value
            ? new Standing(null, answer.Describe(AnswerTargets), from)
            : new Standing(answer.Json, Counted(answer.Json), from);

    /// <summary>A list standing here, as the inputs table reads a supplied value.</summary>
    private string StandingJson(string items)
    {
        // Nested as the inputs table reads a supplied value: by the input, then down to the place.
        JsonNode? node = Answer.Parse(items);

        foreach (var segment in MemberPath.Split('.', StringSplitOptions.RemoveEmptyEntries).Reverse())
            node = new JsonObject { [segment] = node };

        return new JsonObject { [RootName] = node }.ToJsonString();
    }

    private static string? Counted(string? json) =>
        Answer.Parse(json) is JsonArray list ? list.Count == 1 ? "1 item" : $"{list.Count} items" : null;

    /// <summary>What the blueprint leaves standing at a place: its answer, else the type's default.</summary>
    private Standing BlueprintAt(string path) =>
        Tree.FirstOrDefault(row => row.Path == (MemberPath.Length == 0 ? path : path.Length == 0 ? MemberPath : $"{MemberPath}.{path}")) is { } row && ValueSource.Standing(row) is { } standing
            ? new Standing(standing.Json, Counted(standing.Json), standing.Source)
            : Standing.Nothing;

    // ── A list merged into the one above ──

    /// <summary>
    /// The list above as items. Each part that is answered on its own is folded into its item, so a templated key is
    /// read as part of the item. The list is made fresh on each call, so editing an item here never changes what it was
    /// read from.
    /// </summary>
    private List<ListItem> AboveListItems() =>
        ItemSchema is not { } itemSchema ? []
        : OwnIn(AboveValues) is not null ? ListItem.Read(AboveValues, InputName, itemSchema)
        : WrittenIn(AboveValues) is JsonArray written ? ListItem.FromJson(written.ToJsonString(), itemSchema)
        : [];

    /// <summary>The list above as written, which a merge here lies over. Empty when none is written.</summary>
    private IReadOnlyList<JsonNode?> AboveItems => WrittenIn(AboveValues) is JsonArray list ? [.. list] : [];

    /// <summary>
    /// The item above that an item here is laid over: the one it was carried over from, else the one whose key it
    /// writes as a value. Null when the list is not merged, or for an item that it appends.
    /// </summary>
    private ListItem? MatchOf(ListItem item) =>
        !Merges ? null
        : item.Above is { } carried ? carried
        : _ruleKey is { } key && item.Members.TryGetValue(key, out var answer) && answer.Mode == Answer.Value
          && Answer.Parse(answer.Json) is { } wanted
            ? AboveListItems().FirstOrDefault(above => above.Members.TryGetValue(key, out var have) && have.Mode == Answer.Value
                && JsonNode.DeepEquals(Answer.Parse(have.Json), wanted))
            : null;

    /// <summary>
    /// An item carried over whose key is not written as a value. Nothing here could match it, so it is read as it is.
    /// </summary>
    private bool IsReadOnly(ListItem item) =>
        Merges && item.Above is { } above && _ruleKey is { } key && (!above.Members.TryGetValue(key, out var have) || have.Mode != Answer.Value);

    private string? MarkOf(ListItem item)
    {
        if (!Merges)
            return null;

        if (!IsListOfObjects)
        {
            return Answer.Parse(item.Whole.Json) is { } value && AboveItems.Any(above => JsonNode.DeepEquals(above, value))
                ? ListMarks.Inherited
                : ListMarks.Append;
        }

        if (MatchOf(item) is not { } above)
            return ListMarks.Append;

        // Matched: merged where it changes something, else read as it is above.
        return !IsReadOnly(item) && item.Members.Any(pair => pair.Key != _ruleKey && pair.Value.IsSet
                && !(pair.Value.Mode == Answer.Value && above.Members.TryGetValue(pair.Key, out var was) && was.Mode == Answer.Value
                     && JsonNode.DeepEquals(Answer.Parse(pair.Value.Json), Answer.Parse(was.Json))))
            ? ListMarks.Merge
            : ListMarks.Inherited;
    }

    private string? ItemUnsetLabel(ListItem item) => MatchOf(item) is not null ? "Inherit" : "Default";

    private Standing ItemMemberStanding(ListItem item, string member)
    {
        // Said by the layer that wrote that member of that item, as the server attributes it (`ports[0].port`).
        if (MatchOf(item) is { } above && above.Members.TryGetValue(member, out var was) && was.IsSet)
            return Read(was, From(item.AboveIndex is { } at ? $"{InputName}[{at}].{member}" : InputName));

        return ItemSchema?.Properties.FirstOrDefault(property => property.Key == member).Value?.Default is { } fallback
            ? new Standing(fallback.ToJsonString(), null, new ValueSource(ValueSource.Default))
            : Standing.Nothing;
    }

    /// <summary>
    /// The list above, as a merge here starts from it: each item by its key, with everything else about it inherited.
    /// So the layer shows what it reads, and an author changes only what differs.
    /// </summary>
    private List<ListItem> InheritedItems() =>
        IsListOfObjects
            ? [
                .. AboveListItems().Select((above, index) => new ListItem
                {
                    Above = above,
                    AboveIndex = index,
                    // The key as it is above; an item whose key is not a value carries every member, read in place.
                    Members = _ruleKey is { } key && above.Members.TryGetValue(key, out var written) && written.Mode == Answer.Value
                        ? new Dictionary<string, Answer>(StringComparer.Ordinal) { [key] = new Answer { Mode = Answer.Value, Json = written.Json } }
                        : above.Members
                })
            ]
            : [.. AboveListItems().Select((above, index) => new ListItem { Whole = above.Whole, Above = above, AboveIndex = index })];

    /// <summary>
    /// What this layer writes, laid into the list above as the layer reads it. A matched item's changes go on that
    /// item, and the rest go after.
    /// </summary>
    private List<ListItem> Folded(List<ListItem> written)
    {
        var items = InheritedItems();

        foreach (var item in written)
        {
            if (IsListOfObjects && MatchIndex(items, item) is var at and >= 0)
            {
                foreach (var (member, answer) in item.Members.Where(pair => pair.Key != _ruleKey))
                    items[at].Members[member] = answer;
            }
            else if (IsListOfObjects || !items.Any(existing => JsonNode.DeepEquals(Answer.Parse(existing.Whole.Json), Answer.Parse(item.Whole.Json))))
            {
                items.Add(item);
            }
        }

        return items;
    }

    private int MatchIndex(List<ListItem> items, ListItem item) =>
        _ruleKey is { } key && item.Members.TryGetValue(key, out var wanted)
            ? items.FindIndex(candidate => candidate.Members.TryGetValue(key, out var have)
                && JsonNode.DeepEquals(Answer.Parse(have.Json), Answer.Parse(wanted.Json)))
            : -1;

    private bool CanRemove(ListItem item) => !Merges || item.Above is null && MarkOf(item) is not (ListMarks.Inherited or ListMarks.Merge);

    /// <summary>
    /// What a list written here last started from. So when the author switches how it lies over the layer above, a list
    /// that nobody changed is read again.
    /// </summary>
    private string? _seed;

    private string Signature() =>
        string.Join("|", (ItemSchema is { } itemSchema ? ListItem.Write(InputName, _items, itemSchema) : MapEntry.Write(InputName, _entries, EntrySchema))
            .Select(value => value.Name + value.Expression.Literal + value.Expression.Template));

    /// <summary>
    /// Starts the list written here from the one above: items inherited to merge over, or copied to override.
    /// </summary>
    private void Seed()
    {
        _items = Merges ? InheritedItems() : AboveListItems();
        _seed = Signature();
    }

    private void RuleModeChanged(string? mode)
    {
        var untouched = _seed is null || _seed == Signature();
        _ruleMode = mode ?? Merge;

        if (!untouched)
            return;

        if (ItemSchema is not null && _listMode == Answer.Value)
            Seed();
        else if (EntrySchema is not null)
            SeedEntries();
    }

    /// <summary>
    /// Starts the map here from the map above: each entry inherited to merge over, or copied to override.
    /// </summary>
    private void SeedEntries()
    {
        _entries = [
            .. AboveEntries.Select(pair => Merges
                ? new MapEntry { Key = pair.Key, Answer = new Answer() }
                : MapEntry.OfJson(pair.Key, pair.Value, EntrySchema))
        ];
        _seed = Signature();
    }

    // ── A map merged into the one above ──

    /// <summary>The entries the layers above give the map, by key, as written.</summary>
    private IReadOnlyDictionary<string, JsonNode?> AboveEntries =>
        JsonAt(Answer.Parse(SpecVocabulary.SuppliedJson(AboveValues)), InputName) is JsonObject entries
            ? entries.ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal)
            : new Dictionary<string, JsonNode?>(StringComparer.Ordinal);

    private Standing EntryStanding(string key) =>
        AboveEntries.TryGetValue(key, out var value)
            ? new Standing(value?.ToJsonString(), null, From(InputName))
            : Standing.Nothing;

    /// <summary>
    /// When the map is merged, an entry that the map above holds cannot be removed. When it is overridden, any entry
    /// may be removed.
    /// </summary>
    private bool CanRemoveEntry(MapEntry entry) => !Merges || !AboveEntries.ContainsKey(entry.Key);

    private void ListModeChanged(string? mode)
    {
        mode ??= Answer.Unset;
        _listMode = mode;

        // Items start from the list it reads now — merged, each item above inherited; replaced, copied — so one port
        // changed is one edit, not the list retyped.
        if (mode == Answer.Value && _items.Count == 0 && !Layer.IsCommon && ItemSchema is not null)
            Seed();

        if (mode == Answer.Dependency && _whole.Target is null && AnswerTargets.FirstOrDefault(target => target.Offers(Side?.RawJson)) is { } first)
        {
            _whole.Mode = Answer.Dependency;
            _whole.Target = first.Key;
            _whole.Output = first.OutputsFor(Side?.RawJson).FirstOrDefault();
        }
    }

    // ── Saving ──

    private bool CanSave =>
        Input is not null && (
            _readsWhole && (IsObject || EntrySchema is not null) ? _whole.IsComplete
            : IsObject ? _props.Values.All(answer => answer.IsComplete) && ObjectAnswers.AreAnswered(Side!, _props, MemberStanding)
            : ItemSchema is not null ? _listMode switch
            {
                Answer.Value => _items.All(item =>
                    item.Whole.IsComplete && item.Members.Values.All(answer => answer.IsComplete)
                    && (!IsListOfObjects || !item.ByMember || ObjectAnswers.AreAnswered(ItemSchema!, item.Members, member => ItemMemberStanding(item, member)))),
                Answer.Dependency => _whole.IsComplete,
                _ => true
            }
            : EntrySchema is not null ? MapEntry.AreComplete(_entries, EntrySchema)
            : _whole.IsComplete);

    /// <summary>
    /// What the layer says about the input, as the author means it, inherited items and entries included. The server
    /// keeps only what differs from what the layer would read (see ADR017). So the sheet writes the intent, and a CLI
    /// that writes the same intent stores the same layer.
    /// </summary>
    private List<InputValueInput> Written()
    {
        if (_readsWhole && (IsObject || EntrySchema is not null))
            return _whole.Written(InputName) is { } read ? [read] : [];

        if (IsObject)
        {
            // A nested collection this layer wrote inside the object whole goes on standing as a value of its own, so
            // writing the object a member at a time does not lose it.
            var values = Layer.ValuesIn(Version!);
            var nested = NestedCollections
                .Where(member => !values.Any(value => IsUnder(value.Name, $"{InputName}.{member}")))
                .Select(member => (Name: $"{InputName}.{member}", Json: (WrittenIn(values) as JsonObject)?[member]))
                .Where(member => member.Json is not null)
                .Select(member => ValueExpressions.Value(member.Name, ValueExpressions.Literal(member.Json!.ToJsonString())));

            return [.. _props.Select(pair => pair.Value.Written($"{InputName}.{pair.Key}")).OfType<InputValueInput>(), .. nested];
        }

        if (ItemSchema is { } itemSchema)
        {
            return _listMode switch
            {
                // An item read as it is says nothing here; writing it would append it a second time.
                Answer.Value => ListItem.Write(InputName, [.. _items.Where(item => !IsReadOnly(item))], itemSchema),
                Answer.Dependency => _whole.Written(InputName) is { } whole ? [whole] : [],
                _ => []
            };
        }

        if (EntrySchema is not null)
            return MapEntry.Write(InputName, _entries, EntrySchema);

        return _whole.Written(InputName) is { } value ? [value] : [];
    }

    /// <summary>
    /// The rule written with the values. Below Common, it is written for what can be merged whenever the layer says
    /// something about the input. An input answered whole always gets an override, because it replaces what is above
    /// it.
    /// </summary>
    private InputMergeRuleInput? Rule(IReadOnlyList<InputValueInput> values)
    {
        if (Layer.IsCommon)
            return null;

        // Answered whole, it replaces what is above it — parts written above included.
        if (ItemSchema is not null && _listMode == Answer.Dependency || _readsWhole && EntrySchema is not null)
            return new InputMergeRuleInput { InputName = InputName, Mode = Override };

        return HasRule && values.Count > 0
            ? new InputMergeRuleInput
            {
                InputName = InputName,
                Mode = _ruleMode,
                Key = _ruleMode == Merge && IsListOfObjects ? _ruleKey : null
            }
            : null;
    }

    private Task SaveValue()
    {
        var values = Written();
        return Save(() => Send(values, Rule(values)));
    }

    private Task ClearValue() => Save(() => Send([], null));

    private async Task<MutationOutcome> Send(IReadOnlyList<InputValueInput> values, InputMergeRuleInput? rule)
    {
        var input = Layer.ReplacingInput(
            SpecId, Version!, InputName, values, rule, [.. NestedCollections.Select(member => $"{InputName}.{member}")]);
        input.ExpectedConcurrencyToken = SpecVersion;

        return MutationOutcome.From(await Orchestrator.SetInstanceSpecDraftInputs.ExecuteAsync(input), data => data.SetInstanceSpecDraftInputs);
    }

    private void Changed() => StateHasChanged();
}
