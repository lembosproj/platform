using System.Text.Json;
using System.Text.Json.Nodes;

namespace Lembos.Mcp.Tools;

/// <summary>The Orchestrator's public API, as the person the tools read for.</summary>
public interface IPublicApi
{
    /// <summary>Sends one query, and returns the GraphQL response whether or not it carries errors.</summary>
    /// <exception cref="PublicApiUnavailableException">There was no GraphQL response to return.</exception>
    Task<JsonElement> QueryAsync(string document, JsonObject variables, CancellationToken cancellationToken);
}

public sealed class PublicApiUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
