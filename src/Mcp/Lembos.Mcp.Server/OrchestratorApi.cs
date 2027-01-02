using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lembos.Mcp.Server.Access;
using Lembos.Mcp.Tools;

namespace Lembos.Mcp.Server;

/// <summary>The Orchestrator's public API, called with the access of the request being answered.</summary>
internal sealed class OrchestratorApi(HttpClient http, IHttpContextAccessor request, TokenExchange exchange)
    : IPublicApi
{
    public async Task<JsonElement> QueryAsync(
        string document, JsonObject variables, CancellationToken cancellationToken)
    {
        if (request.HttpContext is not { } context || context.Features.Get<DelegatedAccess>() is not { } access)
            throw new InvalidOperationException("No request with a person's access is being answered.");

        using var message = new HttpRequestMessage(HttpMethod.Post, "graphql");
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
        message.Headers.Accept.ParseAdd("application/graphql-response+json");
        message.Content = JsonContent.Create(new JsonObject
        {
            ["query"] = document,
            ["variables"] = variables.DeepClone()
        });

        try
        {
            using var response = await http.SendAsync(message, cancellationToken);

            // The person signed out everywhere, or was locked. Each 401 also counts against this server's address, which
            // everybody's tools share, so the token is not used again.
            if (response.StatusCode is HttpStatusCode.Unauthorized)
            {
                exchange.Forget(DelegatedAccessMiddleware.TokenOf(context.Request)!);
                throw new PublicApiUnavailableException("The platform no longer accepts this sign-in. Sign in again.");
            }

            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);

            // A refusal is a GraphQL response too, whatever its status: a spent limit arrives as 429 with its errors.
            if (body.ValueKind is JsonValueKind.Object
                && (body.TryGetProperty("data", out _) || body.TryGetProperty("errors", out _)))
            {
                return body;
            }

            throw new PublicApiUnavailableException($"The platform's API answered {(int)response.StatusCode}.");
        }
        catch (Exception error) when (error is HttpRequestException or JsonException
                                      || error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new PublicApiUnavailableException("The platform's API did not answer.", error);
        }
    }
}
