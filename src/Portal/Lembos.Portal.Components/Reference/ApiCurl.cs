using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotChocolate.Language;

namespace Lembos.Portal.Components.Reference;

/// <summary>An operation as a command a person runs from their own terminal, with their own token.</summary>
/// <remarks>
/// How a mutation the playground will not send is made: from a tool signed in as the person, with the same request the
/// playground would have sent. The token is left as <c>$TOKEN</c>, because the playground never holds one the browser
/// could copy (ADR009).
/// </remarks>
public static class ApiCurl
{
    // Relaxed, so the body reads as the person wrote it: the default escapes quotes and angle brackets as \u0027 and
    // the like, which the shell quoting below already makes safe.
    private static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <param name="url">The API's public GraphQL address, or null when the installation did not say.</param>
    public static string For(string? url, string document, string? variables)
    {
        var body = new JsonObject { ["query"] = document };
        if (Parsed(variables) is { Count: > 0 } values)
            body["variables"] = values;

        return $"""
            curl -s {url ?? "https://<api-address>/graphql"} \
              -H "Authorization: Bearer $TOKEN" \
              -H "Content-Type: application/json" \
              -d {Quoted(body.ToJsonString(Compact))}
            """;
    }

    /// <summary>Whether the operation is one the playground refuses but a tool may run: a mutation or a subscription.</summary>
    public static bool RunsElsewhere(string document)
    {
        try
        {
            return Utf8GraphQLParser.Parse(document).Definitions.OfType<OperationDefinitionNode>()
                .Any(operation => operation.Operation != OperationType.Query);
        }
        catch (SyntaxException)
        {
            return false;
        }
    }

    /// <summary>Variables that are one JSON object, or none: invalid ones are left out rather than sent broken.</summary>
    private static JsonObject? Parsed(string? variables)
    {
        if (string.IsNullOrWhiteSpace(variables))
            return null;

        try
        {
            return JsonNode.Parse(variables) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>In single quotes for a POSIX shell, where nothing is special but the quote itself.</summary>
    private static string Quoted(string text) => "'" + text.Replace("'", "'\\''") + "'";
}
