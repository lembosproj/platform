using Lembos.Core.Configuration;

namespace Lembos.Mcp.Server.Configuration;

/// <summary>Where AI tools reach this server.</summary>
public sealed class McpConfig : IValidatableConfig
{
    public const string SectionName = "Mcp";

    /// <summary>The path the server answers on, and what Identity registers as the resource (ADR009).</summary>
    public const string Path = "/mcp";

    /// <summary>The server's public origin, such as <c>https://mcp.example.org</c>.</summary>
    /// <remarks>
    /// Stated rather than read from a request, because a tool signs in for the address this server says it has, and
    /// Identity knows that one alone.
    /// </remarks>
    public string Url { get; set; } = string.Empty;

    /// <summary>The address a person gives their AI tool.</summary>
    public Uri Resource => new(new Uri(Url), Path);

    public IEnumerable<string> Validate()
    {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var url)
            || url.Scheme != Uri.UriSchemeHttps && !(url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)
            || url.PathAndQuery is not "/")
        {
            yield return $"{SectionName}:Url is '{Url}'. It must be the server's public https origin, without a path.";
        }
    }
}
