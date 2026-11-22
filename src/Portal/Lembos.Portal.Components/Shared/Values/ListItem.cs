using System.Text.Json.Nodes;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Schema;

namespace Lembos.Portal.Components.Shared.Values;

/// <summary>
/// One item of a list while it is edited. Either each member of an object item is answered (<see cref="Members"/>),
/// or the item is answered whole (<see cref="Whole"/>): a plain value, or an object read from a dependency.
/// </summary>
/// <remarks>
/// The list is stored written whole, with the members each item writes inside it. A member answered another way is
/// stored as a value of its own at the item's place, such as <c>ports[1].port</c> read from a dependency. So the list
/// stays one value, and each part of an item is answered the same way as a property of an object.
/// </remarks>
public sealed class ListItem
{
    /// <summary>The item whole: a plain item's answer, or an object item read from a dependency.</summary>
    public Answer Whole { get; init; } = new();

    public Dictionary<string, Answer> Members { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The item in the list above that this item is carried over from. Null for an item written here.
    /// </summary>
    public ListItem? Above { get; init; }

    /// <summary>The position of <see cref="Above"/> in the list above. Its members' sources are named by it.</summary>
    public int? AboveIndex { get; init; }

    /// <summary>Whether an object item is answered member by member, rather than read whole.</summary>
    public bool ByMember => Whole.Mode != Answer.Dependency;

    /// <summary>
    /// A new item. An object item has its required members ready for a value, since a new item has no value there yet.
    /// </summary>
    public static ListItem New(JsonSchemaNode itemSchema) =>
        itemSchema is { Type: JsonSchemaType.Object }
            ? new ListItem
            {
                Members = itemSchema.Properties
                    .Where(member => itemSchema.IsRequired(member.Key) && member.Value.Default is null)
                    .ToDictionary(member => member.Key, _ => new Answer { Mode = Answer.Value }, StringComparer.Ordinal)
            }
            : new ListItem { Whole = new Answer { Mode = Answer.Value } };

    /// <summary>
    /// The items in a list written whole. A layer starts from them when it writes the list it inherits.
    /// </summary>
    public static List<ListItem> FromJson(string? json, JsonSchemaNode itemSchema) => Items(Answer.Parse(json) as JsonArray ?? [], itemSchema);

    /// <summary>The items a layer writes for list <paramref name="name"/>, in order.</summary>
    public static List<ListItem> Read(IReadOnlyList<IInputValueFields> values, string name, JsonSchemaNode itemSchema)
    {
        var items = Items(Answer.Parse(values.FirstOrDefault(value => value.Name == name).LiteralJson()) as JsonArray ?? [], itemSchema);

        foreach (var value in values)
        {
            if (Part(value.Name, name) is not var (index, member))
                continue;

            while (items.Count <= index)
                items.Add(New(itemSchema));

            if (member is null)
                items[index] = new ListItem { Whole = Answer.Of(value), Members = items[index].Members };
            else
                items[index].Members[member] = Answer.Of(value);
        }

        return items;
    }

    private static List<ListItem> Items(JsonArray written, JsonSchemaNode itemSchema)
    {
        var isObject = itemSchema is { Type: JsonSchemaType.Object };
        return
        [
            .. written.Select(node => isObject
                ? new ListItem
                {
                    Members = (node as JsonObject ?? []).ToDictionary(field => field.Key,
                        field => Answer.OfJson(field.Value), StringComparer.Ordinal)
                }
                : new ListItem { Whole = Answer.OfJson(node) })
        ];
    }

    /// <summary>
    /// The list as it is stored: written whole, and each part that is answered another way as a value of its own.
    /// </summary>
    public static List<InputValueInput> Write(string name, IReadOnlyList<ListItem> items, JsonSchemaNode itemSchema)
    {
        var list = new JsonArray();
        var parts = new List<InputValueInput>();
        var isObject = itemSchema is { Type: JsonSchemaType.Object };

        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];

            if (!isObject || !item.ByMember)
            {
                list.Add(item.Whole.Mode == Answer.Value ? Answer.Parse(item.Whole.Json) : null);

                if (item.Whole.Mode != Answer.Value && item.Whole.Written($"{name}[{index}]") is { } whole)
                    parts.Add(whole);

                continue;
            }

            var fields = new JsonObject();

            foreach (var (member, answer) in item.Members)
            {
                if (answer.Mode == Answer.Value)
                    fields[member] = Answer.Parse(answer.Json);
                else if (answer.Written($"{name}[{index}].{member}") is { } part)
                    parts.Add(part);
            }

            list.Add(fields);
        }

        return [ValueExpressions.Value(name, ValueExpressions.Literal(list.ToJsonString())), .. parts];
    }

    /// <summary>
    /// The item index and member that a value's name points to in list <paramref name="name"/>. Null for any other
    /// name.
    /// </summary>
    private static (int Index, string? Member)? Part(string valueName, string name)
    {
        if (!valueName.StartsWith(name + "[", StringComparison.Ordinal))
            return null;

        var close = valueName.IndexOf(']', name.Length);

        if (close < 0 || !int.TryParse(valueName.AsSpan(name.Length + 1, close - name.Length - 1), out var index))
            return null;

        var rest = valueName[(close + 1)..];
        return (index, rest.StartsWith('.') ? rest[1..] : null);
    }
}
