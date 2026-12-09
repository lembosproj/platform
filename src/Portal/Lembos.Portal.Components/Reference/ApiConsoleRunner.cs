using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotChocolate.Language;

namespace Lembos.Portal.Components.Reference;

/// <summary>What one run of the console answered.</summary>
/// <param name="Status">The HTTP status, or null when the console refused to send the query.</param>
/// <param name="Body">The answer, indented when it is JSON, or why the query was not sent.</param>
public sealed record ApiConsoleResult(int? Status, string Body, TimeSpan Elapsed)
{
    public bool Sent => Status is not null;

    public static ApiConsoleResult Refused(string reason) => new(null, reason, TimeSpan.Zero);
}

/// <summary>Sends a query a person typed in the API reference to the Orchestrator, as that person.</summary>
/// <remarks>
/// Through a client of its own, which carries the person's token and the console's mark. The Orchestrator charges a
/// marked request to the person's rate limits, where it does not charge the Portal's own pages (ADR009).
/// </remarks>
public sealed class ApiConsoleRunner(IHttpClientFactory clients)
{
    public const string ClientName = "api-console";

    /// <summary>The most of an answer the console shows: enough to read, not enough to stall the page.</summary>
    private const int MaxShown = 200_000;

    // Relaxed, because the answer is shown as text, which Blazor escapes. Escaped, every accent read as \u00e9.
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Why the console will not send <paramref name="document"/>, or null when it will.</summary>
    /// <remarks>
    /// Queries only. A change belongs on the page made for it, or in a tool, where the person sees what it does
    /// before they make it. The check is here, on the server, so the browser cannot skip it.
    /// </remarks>
    public static string? Refusal(string document, string? variables)
    {
        DocumentNode parsed;
        try
        {
            parsed = Utf8GraphQLParser.Parse(document);
        }
        catch (SyntaxException exception)
        {
            return $"The query does not parse, at line {exception.Line}, column {exception.Column}: {exception.Message}";
        }

        var operations = parsed.Definitions.OfType<OperationDefinitionNode>().ToList();
        if (operations.Count == 0)
            return "Write a query to run.";
        if (operations.Count > 1)
            return "Write one query at a time.";
        if (operations[0].Operation != OperationType.Query)
            return "Only queries run here. A mutation changes the platform, so make it from its page, or copy it as "
                   + "cURL and run it with a token of your own.";

        if (string.IsNullOrWhiteSpace(variables))
            return null;

        try
        {
            return JsonNode.Parse(variables) is JsonObject ? null : "The variables must be one JSON object.";
        }
        catch (JsonException)
        {
            return "The variables are not valid JSON.";
        }
    }

    public async Task<ApiConsoleResult> RunAsync(string document, string? variables, CancellationToken cancellationToken)
    {
        if (Refusal(document, variables) is { } refusal)
            return ApiConsoleResult.Refused(refusal);

        var body = new JsonObject
        {
            ["query"] = document,
            ["variables"] = string.IsNullOrWhiteSpace(variables) ? null : JsonNode.Parse(variables)
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, (Uri?)null)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/graphql-response+json"));

        var clock = Stopwatch.StartNew();
        using var response = await clients.CreateClient(ClientName).SendAsync(request, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        clock.Stop();

        return new ApiConsoleResult((int)response.StatusCode, Shown(text), clock.Elapsed);
    }

    private static string Shown(string text)
    {
        try
        {
            text = JsonNode.Parse(text)?.ToJsonString(Indented) ?? text;
        }
        catch (JsonException)
        {
            // Not JSON: a proxy's error page, say. Shown as it came, which is the most useful thing to show.
        }

        return text.Length <= MaxShown
            ? text
            : text[..MaxShown] + $"\n\n… cut at {MaxShown:N0} characters. Ask for fewer fields or a smaller page.";
    }
}
