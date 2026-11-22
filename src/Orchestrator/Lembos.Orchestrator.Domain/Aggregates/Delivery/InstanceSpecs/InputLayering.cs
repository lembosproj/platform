using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;

namespace Lembos.Orchestrator.Domain.Aggregates.Delivery.InstanceSpecs;

/// <summary>
/// Lays one layer of a spec version's inputs over the layers above it, input by input, as its merge rules say. A slot
/// reads Common, then its environment's layer over that, then its own layer.
/// </summary>
/// <remarks>
/// It works on the values as written, before anything is resolved, because a placement stores its values and they are
/// resolved where it runs (ADR005). So a list merge matches items on how their key is written, and moves the parts of
/// an item written on their own (<c>ports[1].port</c>) with the item.
/// </remarks>
public static class InputLayering
{
    public static IReadOnlyList<InputValue> Over(
        IReadOnlyList<InputValue> above,
        IReadOnlyList<InputValue> layer,
        IReadOnlyList<InputMergeRule> rules)
    {
        var result = above.ToList();
        var claimed = new HashSet<InputValue>();

        // Each rule over what it names — an input, or a property of one (`ingress.annotations`) — broadest first, so an
        // input overridden whole is cleared before a property's own rule lays this layer's part of it on the result.
        // A rule takes the values under it that no narrower rule does.
        var ordered = rules.OrderBy(rule => ValuePath.Parse(rule.InputName).Count).ToList();

        foreach (var rule in ordered)
        {
            var path = rule.InputName;
            var narrower = ordered.Where(other => other.InputName != path && ValuePath.IsUnder(other.InputName, path)).ToList();
            var mine = layer
                .Where(value => !claimed.Contains(value) && ValuePath.IsUnder(value.Name, path)
                    && !narrower.Any(other => ValuePath.IsUnder(value.Name, other.InputName)))
                .ToList();

            claimed.UnionWith(mine);

            // A property written inside its object above is taken out to stand on its own, so it can be merged or
            // replaced without the object around it.
            Lift(result, path);

            switch (rule.Mode)
            {
                case InputMergeMode.Override:
                    // Instead of what is above: it whole and every part of it go, and what this layer leaves out is the
                    // blueprint's to answer.
                    result.RemoveAll(value => ValuePath.IsUnder(value.Name, path));
                    result.AddRange(mine);
                    break;

                case InputMergeMode.Merge when ListOf(mine, path) is not null && ListOf(result, path) is not null:
                    MergeList(result, mine, path, rule.Key);
                    break;

                default:
                    ByName(result, [.. mine.SelectMany(value => Members(value, path))]);
                    break;
            }
        }

        // What no rule names reads as layers did before rules: each value replaces the one above of its name.
        ByName(result, layer.Where(value => !claimed.Contains(value)));

        return result;
    }

    // ── What a layer keeps ──

    /// <summary>
    /// The layer without what only repeats what it would read anyway. That is a value equal to the one above, a merged
    /// list's item for what it does not change, and a list or map overridden with exactly what is above. A rule left
    /// with nothing to apply to is dropped too.
    /// </summary>
    /// <remarks>
    /// The server decides this, not a form, so every caller (the Portal, a CLI) stores the same layer. A repeated value
    /// would pin today's answer where the author meant "whatever is above".
    /// </remarks>
    public static (IReadOnlyList<InputValue> Values, IReadOnlyList<InputMergeRule> Rules) Differences(
        IReadOnlyList<InputValue> above,
        IReadOnlyList<InputValue> layer,
        IReadOnlyList<InputMergeRule> rules)
    {
        var kept = new List<InputValue>();
        var keptRules = new List<InputMergeRule>();
        var claimed = new HashSet<InputValue>();
        var ordered = rules.OrderBy(rule => ValuePath.Parse(rule.InputName).Count).ToList();
        var lifted = above.ToList();

        foreach (var rule in ordered)
        {
            var path = rule.InputName;
            var narrower = ordered.Where(other => other.InputName != path && ValuePath.IsUnder(other.InputName, path)).ToList();
            var mine = layer
                .Where(value => !claimed.Contains(value) && ValuePath.IsUnder(value.Name, path)
                    && !narrower.Any(other => ValuePath.IsUnder(value.Name, other.InputName)))
                .ToList();

            claimed.UnionWith(mine);
            Lift(lifted, path);

            var theirs = lifted.Where(value => ValuePath.IsUnder(value.Name, path)).ToList();

            if (rule.Mode == InputMergeMode.Override)
            {
                // Overridden with exactly what is above says nothing — kept, it would stop following the layer above.
                if (!SameSet(mine, theirs))
                {
                    kept.AddRange(mine);
                    keptRules.Add(rule);
                }

                continue;
            }

            var differing = ListOf(mine, path) is not null && ListOf(lifted, path) is { } list
                ? ListDifferences(list, mine, path, rule.Key, theirs)
                : [.. mine.SelectMany(value => Members(value, path)).Where(value => !Repeats(value, lifted))];

            if (differing.Count == 0)
                continue;

            kept.AddRange(differing);
            keptRules.Add(rule);
        }

        kept.AddRange(layer.Where(value => !claimed.Contains(value) && !Repeats(value, lifted)));

        return (kept, keptRules);
    }

    /// <summary>
    /// A merged list's items, reduced to what they change. A matched item keeps its key and the members that differ. An
    /// item that changes nothing is dropped. An item that matches nothing stays whole. Each part written on its own
    /// moves with its item to the item's new index.
    /// </summary>
    private static List<InputValue> ListDifferences(
        JsonArray above, List<InputValue> mine, string path, string? key, IReadOnlyList<InputValue> theirs)
    {
        var items = ListOf(mine, path)!;
        var reduced = new JsonArray();
        var moved = new Dictionary<int, int>();

        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var parts = mine.Where(value => ValuePath.ItemOf(value.Name, path)?.Index == index).ToList();

            if (key is null)
            {
                // A plain value already in the list above adds nothing.
                if (above.Any(existing => JsonNode.DeepEquals(existing, item)) && parts.Count == 0)
                    continue;
            }
            else if (item is JsonObject fields && fields[key] is { } wanted
                     && IndexOfMatch(above, key, wanted) is var match and >= 0)
            {
                var original = (JsonObject)above[match]!;
                var changed = new JsonObject { [key] = wanted.DeepClone() };

                foreach (var (member, value) in fields.Where(pair => pair.Key != key))
                {
                    if (!JsonNode.DeepEquals(value, original[member]))
                        changed[member] = value?.DeepClone();
                }

                var changedParts = parts.Where(part => !Repeats(part.Renamed(Rebased(part.Name, path, match)), theirs)).ToList();

                if (changed.Count == 1 && changedParts.Count == 0)
                    continue;

                moved[index] = reduced.Count;
                reduced.Add(changed);
                continue;
            }

            moved[index] = reduced.Count;
            reduced.Add(item?.DeepClone());
        }

        if (reduced.Count == 0)
            return [];

        return
        [
            InputValue.Literal(path, reduced.ToJsonString()),
            .. mine
                .Where(value => ValuePath.ItemOf(value.Name, path) is { } at && moved.ContainsKey(at.Index))
                .Select(value => value.Renamed(Rebased(value.Name, path, moved[ValuePath.ItemOf(value.Name, path)!.Value.Index])))
        ];
    }

    private static int IndexOfMatch(JsonArray list, string key, JsonNode wanted) =>
        IndexOf(list, existing => existing is JsonObject other && JsonNode.DeepEquals(other[key], wanted));

    /// <summary>
    /// A part of a list item named at another index: <c>ports[0].port</c> at 2 is <c>ports[2].port</c>.
    /// </summary>
    private static string Rebased(string name, string path, int index) =>
        ValuePath.ItemOf(name, path) is { } at
            ? at.Path.Length == 0 || at.Path.StartsWith('[') ? $"{path}[{index}]{at.Path}" : $"{path}[{index}].{at.Path}"
            : name;

    /// <summary>
    /// Whether a value only repeats what the layer above already gives at its name: the same value there, or the same
    /// literal inside one written whole above it.
    /// </summary>
    private static bool Repeats(InputValue value, IReadOnlyList<InputValue> above)
    {
        if (above.FirstOrDefault(candidate => candidate.Name == value.Name) is { } same)
            return SameValue(value, same);

        if (LiteralOf(value) is null)
            return false;

        foreach (var whole in above.Where(candidate => LiteralOf(candidate) is not null && ValuePath.IsUnder(value.Name, candidate.Name)))
        {
            if (At(Parse(LiteralOf(whole)), value.Name[(whole.Name.Length + 1)..]) is { } part)
                return JsonNode.DeepEquals(part, Parse(LiteralOf(value)));
        }

        return false;
    }

    /// <summary>
    /// What the values write at a path, as a literal: the value of that name, or the part of one written whole above it
    /// (<c>ingress.annotations</c> inside <c>ingress</c>) — null where nothing literal is written there.
    /// </summary>
    public static JsonNode? WrittenAt(IReadOnlyList<InputValue> values, string path)
    {
        if (values.FirstOrDefault(value => value.Name == path) is { } own)
            return Parse(LiteralOf(own));

        return values
            .Where(value => LiteralOf(value) is not null && value.Name != path && ValuePath.IsUnder(path, value.Name))
            .Select(value => At(Parse(LiteralOf(value)), path[(value.Name.Length + 1)..]))
            .FirstOrDefault(node => node is not null);
    }

    private static JsonNode? At(JsonNode? root, string path)
    {
        var node = root;

        foreach (var segment in ValuePath.Parse(path))
        {
            node = segment.Index is { } index
                ? node is JsonArray list && index < list.Count ? list[index] : null
                : node is JsonObject fields ? fields[segment.Member!] : null;

            if (node is null)
                return null;
        }

        return node;
    }

    // Literals by what they write, so a layer that only spaces its JSON differently is still a repeat; every other case
    // by all it holds — compared by less, two secrets at different vault paths were the same value, and a layer changing
    // only the path was dropped as a repeat of the one above.
    private static bool SameValue(InputValue left, InputValue right) =>
        left.Name == right.Name
        && (left.Expression, right.Expression) switch
        {
            (LiteralExpression one, LiteralExpression other) =>
                JsonNode.DeepEquals(Parse(one.Json), Parse(other.Json)),
            var (one, other) => Equals(one, other)
        };

    /// <summary>The JSON a value writes out, or null where it is not a literal.</summary>
    private static string? LiteralOf(InputValue? value) => (value?.Expression as LiteralExpression)?.Json;

    private static bool SameSet(IReadOnlyList<InputValue> left, IReadOnlyList<InputValue> right) =>
        left.Count == right.Count
        && left.All(value => right.Any(other => SameValue(value, other)));

    /// <summary>
    /// Takes <paramref name="path"/> out of any literal that holds it (<c>ingress</c> written whole) into a value of
    /// its own. Where a value of that name already exists, that value is kept instead.
    /// </summary>
    private static void Lift(List<InputValue> result, string path)
    {
        if (ValuePath.Parse(path).Count < 2)
            return;

        var standsAlready = result.Any(value => value.Name == path);

        for (var at = 0; at < result.Count; at++)
        {
            var value = result[at];

            if (value.Name == path || !ValuePath.IsUnder(path, value.Name) || Parse(LiteralOf(value)) is not { } literal)
                continue;

            var rest = path[(value.Name.Length + 1)..];

            if (Detach(literal, rest) is not var (found, part) || !found)
                continue;

            result[at] = InputValue.Literal(value.Name, literal.ToJsonString());

            if (!standsAlready && part is not null)
            {
                result.Add(InputValue.Literal(path, part.ToJsonString()));
                standsAlready = true;
            }
        }
    }

    private static (bool Found, JsonNode? Part)? Detach(JsonNode root, string path)
    {
        var segments = ValuePath.Parse(path);
        var node = root;

        for (var index = 0; index < segments.Count - 1; index++)
        {
            node = segments[index].Member is { } member ? (node as JsonObject)?[member] : null;

            if (node is null)
                return null;
        }

        if (segments[^1].Member is not { } last || node is not JsonObject parent || !parent.ContainsKey(last))
            return null;

        var part = parent[last];
        parent.Remove(last);
        return (true, part);
    }

    /// <summary>Each value replaces the one of the same name in its place; a new name goes at the end.</summary>
    private static void ByName(List<InputValue> result, IEnumerable<InputValue> values)
    {
        foreach (var value in values)
        {
            var at = result.FindIndex(existing => existing.Name == value.Name);

            if (at >= 0)
                result[at] = value;
            else
                result.Add(value);
        }
    }

    /// <summary>
    /// Splits an object written whole into its members, so a merge by name lays each member over the one above instead
    /// of replacing the object. Any other value is returned as it is.
    /// </summary>
    private static IEnumerable<InputValue> Members(InputValue value, string input)
    {
        if (value.Name != input || Parse(LiteralOf(value)) is not JsonObject fields || fields.Count == 0)
            return [value];

        return fields.Select(field => InputValue.Literal(ValuePath.Member(input, field.Key), field.Value?.ToJsonString() ?? "null"));
    }

    /// <summary>
    /// Merges a list into the list above. An item whose key matches one there is laid over it member by member. Any
    /// other item is appended. In a list of plain values, a value already there is not added twice.
    /// </summary>
    private static void MergeList(List<InputValue> result, List<InputValue> mine, string input, string? key)
    {
        var aboveAt = result.FindIndex(value => value.Name == input);
        var list = (JsonArray)Parse(LiteralOf(result[aboveAt]))!;
        var items = ListOf(mine, input)!;

        var aboveParts = result
            .Select(value => (Value: value, Item: ValuePath.ItemOf(value.Name, input)))
            .Where(part => part.Item is not null)
            .ToList();

        var moved = new Dictionary<int, int>();

        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var match = key is not null && item is JsonObject fields && fields[key] is { } wanted
                ? IndexOf(list, existing => existing is JsonObject other && JsonNode.DeepEquals(other[key], wanted))
                : key is null
                    ? IndexOf(list, existing => JsonNode.DeepEquals(existing, item))
                    : -1;

            if (match < 0)
            {
                list.Add(item?.DeepClone());
                moved[index] = list.Count - 1;
                continue;
            }

            moved[index] = match;

            if (key is null)
                continue;

            // Matched: the item above takes what this one says, member by member, and a part of it answered on its own
            // above gives way to what this layer writes there.
            list[match] = Lay(list[match]?.DeepClone(), item?.DeepClone());

            foreach (var (value, part) in aboveParts.Where(part => part.Item!.Value.Index == match))
            {
                if (Holds(item, part!.Value.Path)
                    || mine.Any(own => ValuePath.ItemOf(own.Name, input) is { } at && at.Index == index && at.Path == part.Value.Path))
                {
                    result.Remove(value);
                }
            }
        }

        result[result.FindIndex(value => value.Name == input)] = InputValue.Literal(input, list.ToJsonString());

        ByName(result, mine
            .Where(value => value.Name != input)
            .Select(value => ValuePath.ItemOf(value.Name, input) is { } at && moved.TryGetValue(at.Index, out var to)
                ? value.Renamed(at.Path.Length == 0 ? $"{input}[{to}]" : $"{input}[{to}].{at.Path}")
                : value));
    }

    private static JsonArray? ListOf(IEnumerable<InputValue> values, string input) =>
        Parse(LiteralOf(values.FirstOrDefault(value => value.Name == input))) as JsonArray;

    private static int IndexOf(JsonArray list, Func<JsonNode?, bool> matches)
    {
        for (var index = 0; index < list.Count; index++)
        {
            if (matches(list[index]))
                return index;
        }

        return -1;
    }

    /// <summary>
    /// <paramref name="over"/> laid on <paramref name="under"/>: member by member where both are objects.
    /// </summary>
    private static JsonNode? Lay(JsonNode? under, JsonNode? over)
    {
        if (under is not JsonObject below || over is not JsonObject above)
            return over;

        foreach (var (name, value) in above.ToList())
        {
            above.Remove(name);
            below[name] = below[name] is JsonObject && value is JsonObject ? Lay(below[name]!.DeepClone(), value) : value;
        }

        return below;
    }

    /// <summary>Whether an item written whole has something at a path below it — <c>tls.secret</c>.</summary>
    private static bool Holds(JsonNode? item, string path)
    {
        var node = item;

        foreach (var segment in ValuePath.Parse(path))
        {
            node = segment.Index is { } index
                ? node is JsonArray list && index < list.Count ? list[index] : null
                : node is JsonObject fields ? fields[segment.Member!] : null;

            if (node is null)
                return false;
        }

        return path.Length > 0;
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
}
