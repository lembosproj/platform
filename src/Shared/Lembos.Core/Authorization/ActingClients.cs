using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lembos.Core.Authorization;

/// <summary>Reads a token's <see cref="LembosClaims.MayAct"/>: the clients its subject lets act for them.</summary>
/// <remarks>
/// In Core because Identity decides an exchange by it, and the MCP server asks a person to sign in again without it.
/// </remarks>
public static class ActingClients
{
    /// <param name="mayAct">
    /// The claim's value: one object, or an array of them where the person let several clients act for them.
    /// </param>
    /// <returns>Their client ids; none for a value this platform did not write, which grants nothing.</returns>
    public static IReadOnlyList<string> In(string? mayAct)
    {
        if (string.IsNullOrEmpty(mayAct))
            return [];

        try
        {
            return JsonNode.Parse(mayAct) switch
            {
                JsonArray actors => [.. actors.Select(ClientOf).OfType<string>()],
                JsonObject actor when ClientOf(actor) is { } client => [client],
                _ => []
            };
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string? ClientOf(JsonNode? actor) =>
        actor is JsonObject named && named["client_id"] is JsonValue id && id.TryGetValue<string>(out var client)
            ? client
            : null;
}
