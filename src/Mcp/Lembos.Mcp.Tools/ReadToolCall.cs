using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lembos.Mcp.Tools;

/// <summary>Calls a read tool and makes its answer small enough to read.</summary>
public static class ReadToolCall
{
    public static async Task<ReadToolAnswer> RunAsync(
        ReadTool tool,
        IReadOnlyDictionary<string, JsonElement> arguments,
        IReadOnlySet<string> permissions,
        IPublicApi api,
        CancellationToken cancellationToken)
    {
        if (Check(tool, arguments) is { Count: > 0 } problems)
            return ReadToolAnswer.Refused(problems);

        var sent = new JsonObject();
        foreach (var argument in tool.Arguments.Select(argument => argument.Name.Value))
        {
            if (arguments.TryGetValue(argument, out var value) && value.ValueKind is not JsonValueKind.Null)
                sent[argument] = JsonNode.Parse(value.GetRawText());
        }

        if (tool.Answer is AnswerShape.Connection)
            sent["first"] = RowsAsked(arguments);

        var document = tool.Document([.. sent.Select(each => each.Key)], permissions);
        var response = await api.QueryAsync(document, sent, cancellationToken);

        var refused = ProblemsIn(response);
        var read = response.TryGetProperty("data", out var data) && data.ValueKind is JsonValueKind.Object
                   && data.TryGetProperty(tool.Name, out var found) && found.ValueKind is not JsonValueKind.Null
            ? JsonNode.Parse(found.GetRawText())
            : null;

        if (read is null)
        {
            return refused.Count > 0
                ? ReadToolAnswer.Refused(refused)
                : ReadToolAnswer.Of(new JsonObject
                {
                    ["found"] = false,
                    ["message"] = NotFound(tool, arguments)
                });
        }

        var answer = tool.Answer switch
        {
            AnswerShape.Connection => Page(read),
            AnswerShape.List => Slice((JsonArray)read, arguments),
            // A count or a name is an answer too, and an answer is always an object.
            _ => Shorten(read, ReadTool.LongestText) as JsonObject ?? new JsonObject { ["value"] = read.DeepClone() }
        };

        // Something inside could not be read while the rest could. Said, so a gap is not taken for an empty value.
        if (refused.Count > 0)
            answer["problems"] = new JsonArray([.. refused]);

        return ReadToolAnswer.Of(answer);
    }

    // ── What is sent ──

    private static List<JsonObject> Check(ReadTool tool, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        var accepted = tool.InputSchema.GetProperty("properties").EnumerateObject()
            .Select(property => property.Name).ToList();
        var required = tool.InputSchema.TryGetProperty("required", out var names)
            ? names.EnumerateArray().Select(name => name.GetString()!).ToList()
            : [];

        List<JsonObject> problems =
        [
            .. arguments.Keys.Where(name => !accepted.Contains(name)).Select(name => Problem(name,
                accepted.Count is 0
                    ? "This tool takes no arguments."
                    : $"There is no such argument. Expected one of: {string.Join(", ", accepted)}.")),
            .. required.Where(name => !arguments.TryGetValue(name, out var value) || value.ValueKind is JsonValueKind.Null)
                .Select(name => Problem(name, "This argument is required."))
        ];

        if (tool.Answer is AnswerShape.Item)
            return problems;

        if (arguments.TryGetValue("first", out var first) && first.ValueKind is not JsonValueKind.Null
            && !(first.ValueKind is JsonValueKind.Number && first.TryGetInt32(out var rows)
                 && rows is >= 1 and <= ReadTool.MaxRows))
        {
            problems.Add(Problem("first", $"Ask for 1 to {ReadTool.MaxRows} rows."));
        }

        if (tool.PagedHere && arguments.TryGetValue("after", out var after) && after.ValueKind is not JsonValueKind.Null
            && RowsBefore(after) is null)
        {
            problems.Add(Problem("after", "This is not a next cursor of this tool."));
        }

        return problems;
    }

    private static JsonObject Problem(string field, string message) =>
        new() { ["code"] = "VALIDATION", ["field"] = field, ["message"] = message };

    private static int RowsAsked(IReadOnlyDictionary<string, JsonElement> arguments) =>
        arguments.TryGetValue("first", out var first) && first.ValueKind is JsonValueKind.Number
            ? first.GetInt32()
            : ReadTool.DefaultRows;

    private static int? RowsBefore(JsonElement cursor) =>
        cursor.ValueKind is JsonValueKind.String
        && int.TryParse(cursor.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var rows)
            ? rows
            : null;

    // ── What comes back ──

    /// <summary>
    /// Says where else to look when a short name found nothing. Told only that there is none, an agent may report that
    /// what it was asked about does not exist.
    /// </summary>
    private static string NotFound(ReadTool tool, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        if (!tool.Name.EndsWith("ByName", StringComparison.Ordinal)
            || !arguments.TryGetValue("name", out var name) || name.ToString().Contains('/'))
        {
            return "There is none, or this person may not read it.";
        }

        return "There is none in the default namespace, which a short name means, or this person may not read it. "
               + "For another namespace, give the full name, namespace/name."
               + (tool.SearchedWith is { } list ? $" The tool {list} finds it by a search for the short one." : "");
    }

    private static JsonObject Page(JsonNode connection) => new()
    {
        ["total"] = connection["totalCount"]?.DeepClone(),
        ["rows"] = Shorten(connection["nodes"], ReadTool.LongestTextInside) ?? new JsonArray(),
        ["next"] = connection["pageInfo"]?["hasNextPage"]?.GetValue<bool>() is true
            ? connection["pageInfo"]!["endCursor"]?.DeepClone()
            : null
    };

    private static JsonObject Slice(JsonArray all, IReadOnlyDictionary<string, JsonElement> arguments)
    {
        var start = arguments.TryGetValue("after", out var after) ? RowsBefore(after) ?? 0 : 0;
        var rows = all.Skip(start).Take(RowsAsked(arguments)).Select(row => Shorten(row, ReadTool.LongestTextInside)).ToArray();
        var end = start + rows.Length;

        return new JsonObject
        {
            ["total"] = all.Count,
            ["rows"] = new JsonArray(rows),
            ["next"] = rows.Length > 0 && end < all.Count ? end.ToString(CultureInfo.InvariantCulture) : null
        };
    }

    /// <summary>A copy with its long lists and texts cut, each saying how much was left out.</summary>
    /// <remarks>
    /// A text the tool was asked for, such as a page of documentation, is cut far later than one that came along
    /// inside something else, such as each version of an API's document.
    /// </remarks>
    private static JsonNode? Shorten(JsonNode? node, int longestText)
    {
        switch (node)
        {
            case JsonArray list:
                return new JsonArray([.. list.Take(ReadTool.MaxRows).Select(each => Shorten(each, ReadTool.LongestTextInside))]);

            case JsonObject item:
                var copy = new JsonObject();
                foreach (var (answered, value) in item)
                {
                    var name = Selection.NameOf(answered);

                    if (TextIn(value) is { } text && text.Length > longestText)
                    {
                        copy[name] = text[..longestText];
                        copy[$"{name}CharactersLeftOut"] = text.Length - longestText;
                        continue;
                    }

                    copy[name] = Shorten(value, ReadTool.LongestTextInside);

                    if (value is JsonArray { Count: > ReadTool.MaxRows } cut)
                        copy[$"{name}LeftOut"] = cut.Count - ReadTool.MaxRows;
                }

                return copy;

            default:
                return node?.DeepClone();
        }
    }

    private static string? TextIn(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>The API's errors, each with the argument it is about where the API names one.</summary>
    private static List<JsonObject> ProblemsIn(JsonElement response)
    {
        if (!response.TryGetProperty("errors", out var errors) || errors.ValueKind is not JsonValueKind.Array)
            return [];

        return [.. errors.EnumerateArray().SelectMany(ProblemsOf)];
    }

    private static IEnumerable<JsonObject> ProblemsOf(JsonElement error)
    {
        var extensions = error.TryGetProperty("extensions", out var found) && found.ValueKind is JsonValueKind.Object
            ? found
            : default;
        var code = Extension(extensions, "code") is { ValueKind: JsonValueKind.String } named
            ? named.GetString()!
            : "INVALID_REQUEST";

        if (Extension(extensions, "errors") is { ValueKind: JsonValueKind.Object } byField)
        {
            foreach (var field in byField.EnumerateObject())
            {
                foreach (var message in MessagesIn(field.Value))
                    yield return new JsonObject { ["code"] = code, ["field"] = field.Name, ["message"] = message };
            }

            yield break;
        }

        var problem = new JsonObject
        {
            ["code"] = code,
            ["message"] = error.TryGetProperty("message", out var text) ? text.GetString() : "The request was refused."
        };

        // Without the query's own name, which the agent knows; a path that is only that says nothing more.
        if (error.TryGetProperty("path", out var path) && path.ValueKind is JsonValueKind.Array && path.GetArrayLength() > 1)
            problem["at"] = string.Join('.', path.EnumerateArray().Skip(1).Select(step => Selection.NameOf(step.ToString())));

        if (Extension(extensions, "retryAfter") is { } retryAfter)
            problem["retryAfter"] = JsonNode.Parse(retryAfter.GetRawText());

        yield return problem;
    }

    private static JsonElement? Extension(JsonElement extensions, string name) =>
        extensions.ValueKind is JsonValueKind.Object && extensions.TryGetProperty(name, out var value) ? value : null;

    private static IEnumerable<string> MessagesIn(JsonElement messages) =>
        messages.ValueKind is JsonValueKind.Array
            ? messages.EnumerateArray().Select(message => message.ToString())
            : [messages.ToString()];
}
