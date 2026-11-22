using System.Text.Json.Nodes;
using Lembos.Core.Delivery;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared.Schema;

namespace Lembos.Portal.Components.Shared.Values;

/// <summary>
/// One entry of a map while it is edited: its key, and how it is answered. It is stored as a value of its own, named by
/// the key (<c>annotations.team</c>), the same way as an object's member.
/// </summary>
/// <remarks>
/// An entry whose value is an object with declared fields is answered one field at a time, as a list item is
/// (<see cref="ListItem"/>). Each field is then a value of its own at the entry's place, such as
/// <c>resourceBindings.cartDb.endpoint</c> read from a dependency. Or the entry is answered whole, where a secret or a
/// dependency answers all of it. If an entry could only be answered whole, a binding could not take its endpoint and
/// its secret's path from two outputs of the same resource.
/// </remarks>
public sealed class MapEntry
{
    public string Key { get; set; } = string.Empty;

    public Answer Answer { get; init; } = new() { Mode = Answer.Value };

    /// <summary>Each field of an object entry, where it is answered a field at a time.</summary>
    public Dictionary<string, Answer> Members { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Whether an object entry is answered a field at a time, rather than read whole.</summary>
    public bool ByMember => Answer.Mode is not (Answer.Secret or Answer.Dependency);

    /// <summary>Whether entries of <paramref name="valueSchema"/> are answered a field at a time.</summary>
    public static bool HasMembers(JsonSchemaNode? valueSchema) =>
        valueSchema is { Type: JsonSchemaType.Object } schema && schema.Properties.Count > 0;

    /// <summary>A new entry. An object entry is ready for its fields, and any other entry for a value.</summary>
    public static MapEntry New(JsonSchemaNode? valueSchema) =>
        HasMembers(valueSchema) ? new MapEntry { Answer = new Answer() } : new MapEntry();

    /// <summary>
    /// The entry for a value written as JSON. Each field of an object entry becomes a value of its own.
    /// </summary>
    public static MapEntry OfJson(string key, JsonNode? node, JsonSchemaNode? valueSchema) =>
        HasMembers(valueSchema) && node is JsonObject fields
            ? new MapEntry
            {
                Key = key,
                Answer = new Answer(),
                Members = fields.ToDictionary(field => field.Key, field => Answer.OfJson(field.Value), StringComparer.Ordinal)
            }
            : new MapEntry { Key = key, Answer = Answer.OfJson(node) };

    /// <summary>
    /// The entries a layer writes for map <paramref name="name"/>: its own values, and any written whole.
    /// </summary>
    public static List<MapEntry> Read(IReadOnlyList<IInputValueFields> values, string name, JsonSchemaNode? valueSchema = null)
    {
        var entries = (Answer.Parse(values.FirstOrDefault(value => value.Name == name).LiteralJson()) as JsonObject ?? [])
            .Select(field => OfJson(field.Key, field.Value, valueSchema))
            .ToList();

        var depth = ValueName.Parse(name).Count;

        foreach (var value in values.Where(value => value.Name.StartsWith(name + ".", StringComparison.Ordinal)
                                                    || value.Name.StartsWith(name + "[\"", StringComparison.Ordinal)))
        {
            var (rest, keyAndField) = EntryOf(value.Name, name, depth, valueSchema);

            if (keyAndField is var (key, field))
            {
                var entry = entries.FirstOrDefault(entry => entry.Key == key);

                if (entry is null || !entry.ByMember)
                {
                    entries.Remove(entry!);
                    entries.Add(entry = new MapEntry { Key = key, Answer = new Answer() });
                }

                entry.Members[field] = Answer.Of(value);
                continue;
            }

            entries.RemoveAll(entry => entry.Key == rest);
            entries.Add(value.LiteralJson() is { } json
                ? OfJson(rest, Answer.Parse(json), valueSchema)
                : new MapEntry { Key = rest, Answer = Answer.Of(value) });
        }

        return entries;
    }

    /// <remarks>
    /// Each entry is named by its key in the grammar the Orchestrator reads (<see cref="ValueName"/>): a key with a dot,
    /// as most Kubernetes keys have, in quotes. Joined with a dot, <c>nodeSelector.lembos.dev/role</c> was placed as
    /// <c>{lembos: {"dev/role": ...}}</c>.
    /// </remarks>
    public static List<InputValueInput> Write(string name, IEnumerable<MapEntry> entries, JsonSchemaNode? valueSchema = null) =>
    [
        .. entries.SelectMany(entry => HasMembers(valueSchema) && entry.ByMember
            ? entry.Members.Select(member => member.Value.Written(ValueName.Member(ValueName.Member(name, entry.Key), member.Key)))
            : [entry.Answer.Written(ValueName.Member(name, entry.Key))]).OfType<InputValueInput>()
    ];

    /// <summary>
    /// Whether every entry has a key of its own and an answer. An object entry needs an answer for each field it sets
    /// and for every field its type requires. An object entry that sets no field writes nothing. Below Common, that is
    /// what leaves the entry from the layer above as it is.
    /// </summary>
    public static bool AreComplete(IReadOnlyList<MapEntry> entries, JsonSchemaNode? valueSchema = null) =>
        entries.All(entry => entry.Key.Length > 0 && (HasMembers(valueSchema) && entry.ByMember
            ? entry.Members.Values.All(answer => answer.IsComplete)
              && ObjectAnswers.AreAnswered(valueSchema!, entry.Members, null)
            : entry.Answer.IsComplete))
        && entries.Select(entry => entry.Key).Distinct(StringComparer.Ordinal).Count() == entries.Count;

    /// <summary>
    /// The entry a value names below map <paramref name="name"/>: its key, and the field when it names one of an object
    /// entry's fields. <c>Whole</c> is the key where the value names a whole entry.
    /// </summary>
    /// <remarks>
    /// Read by the grammar names are written in. A name stored before keys were quoted, <c>annotations.lembos.dev/role</c>,
    /// has more steps than an entry and a field; it is read as before, the rest of the name as the key.
    /// </remarks>
    private static (string Whole, (string Key, string Field)? KeyAndField) EntryOf(
        string valueName, string name, int depth, JsonSchemaNode? valueSchema)
    {
        var under = ValueName.Parse(valueName).Skip(depth).ToList();

        if (under is [{ Member: { } key }])
            return (key, null);

        if (under is [{ Member: { } entry }, { Member: { } field }] && HasMembers(valueSchema)
            && valueSchema!.Properties.Any(property => property.Key == field))
        {
            return (entry, (entry, field));
        }

        var rest = valueName[(name.Length + 1)..];
        return (rest, FieldOf(rest, valueSchema));
    }

    /// <summary>
    /// The entry and field that a value's name points to below the map, such as <c>cartDb.endpoint</c>, when its last
    /// segment is a field the entries declare. Null for a value that names a whole entry, whose key may itself contain
    /// a dot.
    /// </summary>
    private static (string Key, string Field)? FieldOf(string rest, JsonSchemaNode? valueSchema)
    {
        var dot = rest.LastIndexOf('.');

        return HasMembers(valueSchema) && dot > 0 && valueSchema!.Properties.Any(property => property.Key == rest[(dot + 1)..])
            ? (rest[..dot], rest[(dot + 1)..])
            : null;
    }
}
