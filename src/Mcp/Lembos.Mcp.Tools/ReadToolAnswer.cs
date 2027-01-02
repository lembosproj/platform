using System.Text.Json.Nodes;

namespace Lembos.Mcp.Tools;

/// <summary>What a tool answers with: what was read, or what was refused and why, as data either way.</summary>
public sealed record ReadToolAnswer(JsonObject Content, bool IsRefusal)
{
    internal static ReadToolAnswer Of(JsonObject content) => new(content, IsRefusal: false);

    public static ReadToolAnswer Refused(string code, string message, string? field = null)
    {
        var problem = new JsonObject { ["code"] = code, ["message"] = message };
        if (field is not null)
            problem["field"] = field;

        return Refused([problem]);
    }

    internal static ReadToolAnswer Refused(IEnumerable<JsonObject> problems) =>
        new(new JsonObject { ["problems"] = new JsonArray([.. problems]) }, IsRefusal: true);
}
