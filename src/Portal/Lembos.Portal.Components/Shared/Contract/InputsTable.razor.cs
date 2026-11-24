using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Schema;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace Lembos.Portal.Components.Shared.Contract;

public partial class InputsTable : ComponentBase
{
    [Parameter, EditorRequired] public IReadOnlyList<IInputDefinitionFields> Inputs { get; set; } = [];

    [Parameter] public string Empty { get; set; } = "Takes nothing.";

    /// <summary>
    /// Whether to show only the name, type and value columns. This is for reading what something holds, where who
    /// provides each place and what the blueprint answers matter to the version, not to this reader.
    /// </summary>
    [Parameter] public bool Compact { get; set; }

    /// <summary>
    /// What a version or slot supplies, as one JSON object by name. When it is given, the table is laid out the way a
    /// version is read. Its Value column shows what is supplied, else what the blueprint answers. Beside it is what the
    /// value resolves to, or a default where nothing resolves. Null leaves the column out.
    /// </summary>
    [Parameter] public string? Supplied { get; set; }

    /// <summary>
    /// What the layers above write, as one JSON object by name. Where neither the resolution nor this layer says what a
    /// map holds, the map's entries are read from here. So a map of bindings that cannot be resolved yet is still
    /// shown as its bindings.
    /// </summary>
    [Parameter] public string? Written { get; set; }

    /// <summary>What the inputs resolve to, as one JSON object by name. Null leaves the column out.</summary>
    [Parameter] public string? Resolved { get; set; }

    [Parameter] public string ResolvedLabel { get; set; } = "Resolved";

    /// <summary>
    /// Whether <see cref="Resolved"/> is shown in the Value column rather than in a column of its own. Where a place's
    /// value is known, it is shown first, then where it comes from (<see cref="Sources"/>). Where it is not known yet,
    /// what is written there is shown in its place.
    /// </summary>
    [Parameter] public bool ResolvedInValue { get; set; }

    /// <summary>
    /// Actions on a collection nested in an input, shown at the end of its own row. The collection is a map or a list
    /// that is a property of an object. It merges or is replaced on its own, so it is edited on its own, not with the
    /// object around it.
    /// </summary>
    [Parameter] public RenderFragment<MemberRow>? MemberActions { get; set; }

    /// <summary>Whether a member row is a collection — a map or a list — nested in its input.</summary>
    private static bool IsCollection(IInputDefinitionFields input, ContractRow row)
    {
        var node = JsonSchemaNode.Parse(input.TypeSchema);

        foreach (var segment in row.Path.Split('.'))
        {
            if (segment.StartsWith('[') || node.Properties.FirstOrDefault(member => member.Key == segment).Value is not { } next)
                return false;

            node = next;
        }

        return node.Type is JsonSchemaType.Map or JsonSchemaType.Array;
    }

    /// <summary>
    /// A note that an input's own row shows under its value, by input name. It says how a layer lies over the one
    /// above.
    /// </summary>
    [Parameter] public IReadOnlyDictionary<string, string>? Notes { get; set; }

    /// <summary>Where each value a layer reads comes from, by name (<see cref="ValueSource.Of"/>).</summary>
    [Parameter] public IReadOnlyDictionary<string, ValueSource>? Sources { get; set; }

    /// <summary>Whether the resolution is drawn as its own column.</summary>
    private bool ResolvedColumn => Resolved is not null && !ResolvedInValue;

    // ── What a tool was applied with, and what differs now ──

    /// <summary>
    /// The Value column's heading: "Applied with" on an instance, whose values are what its tool was given.
    /// </summary>
    [Parameter] public string ValueLabel { get; set; } = "Value";

    /// <summary>
    /// The text that an input's own row shows in the Value column where nothing is known or supplied and there is no
    /// default. It marks an input that its tool was not given. Null shows what the blueprint answers there instead, as
    /// for a layer that is not known yet.
    /// </summary>
    [Parameter] public string? NotGiven { get; set; }

    /// <summary>
    /// Values shown in a column beside the Value column, as one JSON object by name, for the inputs in
    /// <see cref="Changes"/> only. They are what an instance would be applied with now, beside what it was applied
    /// with. Null leaves the column out.
    /// </summary>
    [Parameter] public string? Compared { get; set; }

    [Parameter] public string ComparedLabel { get; set; } = "Now";

    /// <summary>
    /// The inputs whose value in <see cref="Compared"/> differs from the one in the Value column, each with a word for
    /// how: "changed", "added" or "removed". Their rows are marked, with the word under the name. Only these inputs
    /// are shown in the compared column, so a value that is the same on both sides is not written twice.
    /// </summary>
    [Parameter] public IReadOnlyDictionary<string, string>? Changes { get; set; }

    private bool ComparedColumn => Compared is not null;

    /// <summary>
    /// The value at a place as the Value column shows it: what it resolved to there, else what is supplied.
    /// </summary>
    private string? ShownAt(IInputDefinitionFields input, string path) =>
        SchemaText.ValueAt(ResolvedInValue ? Resolved : Supplied, input.Name, path);

    private string? RowClass(IInputDefinitionFields input, ContractRow row) =>
        row.Depth == 0 && Changes?.ContainsKey(input.Name) == true ? "contract-changed" : null;

    /// <summary>
    /// Where the value at a place comes from. It is what the layers say of the place, else what they say of the values
    /// set below it, because a map written one entry field at a time has no value of its own. Else it is the
    /// blueprint's answer, else the default.
    /// </summary>
    private ValueSource? SourceOf(IInputDefinitionFields input, string path, ContractRow? row) =>
        (Sources is null ? null : ValueSource.At(Sources, input.Name, path) ?? ValueSource.Below(Sources, input.Name, path))
        ?? (row?.Answer is { } answer ? ValueSource.Answered(answer) : null)
        ?? (row?.Default is not null ? new ValueSource(ValueSource.Default) : null);

    /// <summary>
    /// Actions on an input, shown at the end of the input's own row. A member's row has none, because a member is set
    /// with the whole input.
    /// </summary>
    [Parameter] public RenderFragment<IInputDefinitionFields>? RowActions { get; set; }

    /// <summary>
    /// A line under an input's name, by input name. On a blueprint's own page it says how the input relates to its
    /// tool.
    /// </summary>
    [Parameter] public IReadOnlyDictionary<string, string>? Remarks { get; set; }

    /// <summary>The text shown for an input that the column holds no value for. Empty shows nothing.</summary>
    [Parameter] public string ResolvedAbsent { get; set; } = "not known yet";

    /// <summary>
    /// Whether to show every column: who owns and provides each place, the blueprint's answer and its default. Not with
    /// <see cref="Compact"/>, and not beside <see cref="Supplied"/>. A version shows what it supplies (or what the
    /// blueprint answers) and what that resolves to. Who provides what belongs on the blueprint's page.
    /// </summary>
    private bool Full => !Compact && Supplied is null;

    private IReadOnlyList<string> Headings =>
    [
        "Name",
        "Type",
        .. Full ? ["Owner", "Provider", "Value", "Default"] : Array.Empty<string>(),
        .. Supplied is not null ? [ValueLabel] : Array.Empty<string>(),
        .. ResolvedColumn ? [ResolvedLabel] : Array.Empty<string>(),
        .. ComparedColumn ? [ComparedLabel] : Array.Empty<string>()
    ];

    private readonly ContractTreeState _tree = new();

    private static string EntryCount(int count) => count == 1 ? "1 entry" : $"{count} entries";

    private static string FieldCount(int count) => count == 1 ? "1 field" : $"{count} fields";

    /// <summary>
    /// The fields of a map's entry where the map's values are objects with declared fields, such as a binding's
    /// endpoint, url and secretRef. They come in the order that the type declares them. Empty for any other entry,
    /// which is shown as one value.
    /// </summary>
    private static IReadOnlyList<(string Field, string Json)> FieldsOf(IInputDefinitionFields input, ContractRow row, string json)
    {
        if (row.Depth != 0 || MapFields(input.TypeSchema) is not { Count: > 0 } declared || Parse(json) is not JsonObject value)
            return [];

        return
        [
            .. declared.Where(field => value.ContainsKey(field.Key)).Select(field => (field.Key, value[field.Key]?.ToJsonString() ?? "null")),
            .. value.Where(field => declared.All(known => known.Key != field.Key)).Select(field => (field.Key, field.Value?.ToJsonString() ?? "null"))
        ];
    }

    /// <summary>The type of a field of a map entry, as its row shows it.</summary>
    private static string FieldType(IInputDefinitionFields input, string field) =>
        MapFields(input.TypeSchema)?.FirstOrDefault(known => known.Key == field).Value is { } type ? SchemaText.TypeOf(type) : "any";

    /// <summary>
    /// Each field that a map's values declare, with its type schema. Null for a map of anything else.
    /// </summary>
    private static IReadOnlyList<KeyValuePair<string, string>>? MapFields(string? typeSchema) =>
        // additionalProperties is a schema or a boolean — true for a map of anything — so it is matched, not indexed.
        Parse(typeSchema) is JsonObject { } schema
        && schema["additionalProperties"] is JsonObject values && values["properties"] is JsonObject properties
            ? [.. properties.Select(property => KeyValuePair.Create(property.Key, property.Value?.ToJsonString() ?? "{}"))]
            : null;

    /// <summary>
    /// Whether a place is written as an expression, which is read from somewhere, rather than as a value.
    /// </summary>
    private static bool IsExpression(ValueSource? source) =>
        source is { Word: ValueSource.Ref or ValueSource.Template or ValueSource.Derived or ValueSource.Secret };

    /// <summary>
    /// The source shown under a place whose value is not known yet. An inherited expression is shown as it is written
    /// above, because the value is the expression until it is placed. Any other source is shown as it is.
    /// </summary>
    private static ValueSource? Unknown(ValueSource? source) =>
        source is { Word: ValueSource.Inherited, Origin: { } origin } && IsExpression(origin) ? origin : source;

    /// <summary>A list's or a map's default by its count, or null for a default that is one value.</summary>
    private static string? CollectionCount(string json, bool hasMembers) => Parse(json) switch
    {
        JsonArray { Count: > 0 } items => ItemCount(items.Count),
        JsonObject { Count: > 0 } entries when !hasMembers => EntryCount(entries.Count),
        _ => null
    };

    private static string Pretty(string json) =>
        Parse(json)?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? json;

    private IReadOnlySet<string> ClosedFor(string name) => _tree.ClosedFor(name);

    private bool IsOpen(string name, ContractRow row) => _tree.IsOpen(name, row);

    private EventCallback ToggleFor(string name, ContractRow row) =>
        EventCallback.Factory.Create(this, () => _tree.Toggle(name, row));

    // ── A list, item by item ──
    //
    // Where a value is shown, a list of objects reads as its items — "2 items", then each one, closed until opened,
    // with its members and their values — rather than the item type's members once under the list, which read as
    // though the list were an object. Without a value (the blueprint's own page) the item type is what there is to read.

    private readonly HashSet<string> _openItems = new(StringComparer.Ordinal);

    /// <summary>
    /// Where a list's item members sit in the tree: <c>[]</c> under the input, <c>hosts.[]</c> under a member.
    /// </summary>
    private static string ItemPrefix(ContractRow row) => row.Path.Length == 0 ? "[]" : $"{row.Path}.[]";

    private static string ItemPath(ContractRow row, int index) => row.Path.Length == 0 ? $"[{index}]" : $"{row.Path}.[{index}]";

    /// <summary>Every row below a list row's item type, each at the depth it has in the tree.</summary>
    private static IReadOnlyList<ContractRow> MembersOf(IReadOnlyList<ContractRow> tree, ContractRow row)
    {
        var prefix = ItemPrefix(row) + ".";
        return [.. tree.Where(member => member.Path.StartsWith(prefix, StringComparison.Ordinal))];
    }

    /// <summary>
    /// The items that a list row holds in what is shown: what it resolves to, else what is supplied. Null where there
    /// is no list.
    /// </summary>
    private IReadOnlyList<JsonNode?>? ItemsOf(IInputDefinitionFields input, IReadOnlyList<ContractRow> tree, ContractRow row)
    {
        if (Supplied is null && Resolved is null)
            return null;

        var items = Parse(Resolved is null ? null : SchemaText.ValueAt(Resolved, input.Name, row.Path)) as JsonArray
                    ?? Parse(Supplied is null ? null : SchemaText.ValueAt(Supplied, input.Name, row.Path)) as JsonArray;

        return items is null ? null : [.. items];
    }

    /// <summary>
    /// Whether a row is a member of the item type of a list that is drawn item by item. Such a row is drawn under each
    /// item instead.
    /// </summary>
    private bool IsItemMember(IInputDefinitionFields input, IReadOnlyList<ContractRow> tree, ContractRow row) =>
        row.Path.Contains("[]", StringComparison.Ordinal)
        && tree.Any(list => !list.Path.Contains("[]", StringComparison.Ordinal)
                            && row.Path.StartsWith(ItemPrefix(list) + ".", StringComparison.Ordinal)
                            && ItemsOf(input, tree, list) is not null);

    private static int? Count(string? json) => Parse(json) is JsonArray items ? items.Count : null;

    private static string ItemCount(int count) => count == 1 ? "1 item" : $"{count} items";

    /// <summary>
    /// The label of an item: its position, and its first member's value where that is a plain value, as in
    /// <c>#1 · http</c>.
    /// </summary>
    private static string ItemLabel(JsonNode? item, int index, IReadOnlyList<ContractRow> members) =>
        item is JsonObject fields && members.FirstOrDefault() is { } first && fields[first.Name] is JsonValue value
            ? $"#{index + 1} · {value}"
            : $"#{index + 1}";

    /// <summary>
    /// Whether an item is a plain value, shown on its own row, rather than an object that opens onto its members.
    /// </summary>
    private static bool IsPlain(JsonNode? item) => item is not JsonObject and not JsonArray;

    private bool IsItemOpen(string name, string path) => _openItems.Contains($"{name}:{path}");

    private EventCallback ToggleItem(string name, string path) =>
        EventCallback.Factory.Create(this, () =>
        {
            if (!_openItems.Remove($"{name}:{path}"))
                _openItems.Add($"{name}:{path}");
        });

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
}
