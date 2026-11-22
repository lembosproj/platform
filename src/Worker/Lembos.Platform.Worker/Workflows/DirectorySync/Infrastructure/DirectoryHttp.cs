using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Lembos.Platform.Worker.Workflows.DirectorySync.Infrastructure;

/// <summary>One page a directory answered: its body, and the headers that say whether another follows.</summary>
internal sealed record DirectoryPage(JsonElement Body, HttpResponseHeaders Headers)
{
    /// <summary>The next page's address from a <c>Link</c> header (RFC 8288), as Okta and GitLab send it.</summary>
    public Uri? NextLink =>
        Headers.TryGetValues("Link", out var values)
            ? values.SelectMany(value => value.Split(','))
                .Select(link => link.Split(';', StringSplitOptions.TrimEntries))
                .Where(parts => parts.Skip(1).Any(parameter =>
                    parameter.Replace(" ", "", StringComparison.Ordinal) is "rel=\"next\"" or "rel=next"))
                .Select(parts => Uri.TryCreate(parts[0].Trim('<', '>'), UriKind.Absolute, out var next) ? next : null)
                .FirstOrDefault(next => next is not null)
            : null;
}

internal static class DirectoryHttp
{
    /// <summary>
    /// Sends one request and returns the page it answered, or null for a 404 when <paramref name="notFoundIsEmpty"/>.
    /// </summary>
    /// <remarks>
    /// Every other answer that is not a JSON success throws. A refusal, an expired token or a proxy's HTML page read as
    /// an empty page would mean everyone on it had left. The deprovisioning guard is the last check, not the only one.
    /// </remarks>
    public static async Task<DirectoryPage?> SendAsync(
        HttpClient client,
        HttpRequestMessage request,
        string directory,
        string what,
        bool notFoundIsEmpty,
        CancellationToken cancellationToken)
    {
        using var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        DirectoryRateLimitedException.ThrowIfLimited(response, body, directory);

        if (notFoundIsEmpty && response.StatusCode is HttpStatusCode.NotFound)
            return null;

        if (!response.IsSuccessStatusCode)
            throw new DirectoryRefusedException(response.StatusCode, $"{directory} refused {what}: {(int)response.StatusCode} {body}");

        return new DirectoryPage(DirectoryJson.Parse(body, directory, what), response.Headers);
    }
}

/// <summary>
/// A directory answered with a refusal rather than a roster. Its status says whether the credential was the cause.
/// </summary>
internal sealed class DirectoryRefusedException(HttpStatusCode status, string message) : InvalidOperationException(message)
{
    public HttpStatusCode Status { get; } = status;

    /// <summary>The token was not accepted, or may not read what was asked — waiting changes neither.</summary>
    public bool IsCredential => Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
}

internal static class DirectoryJson
{
    /// <summary>A field's text, or null when the directory returned null or an empty string.</summary>
    public static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value)
        && value.ValueKind is JsonValueKind.String
        && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    /// <summary>
    /// The text at the first of <paramref name="paths"/> that holds any, each a dotted path into
    /// <paramref name="element"/> — <c>profile.email</c>.
    /// </summary>
    public static string? Select(JsonElement element, IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            var current = element;
            var segments = path.Split('.');

            foreach (var segment in segments[..^1])
            {
                if (current.ValueKind is not JsonValueKind.Object || !current.TryGetProperty(segment, out current))
                    break;
            }

            if (current.ValueKind is JsonValueKind.Object && Text(current, segments[^1]) is { } found)
                return found;
        }

        return null;
    }

    /// <summary>
    /// The body as JSON. A body that is not JSON throws, naming the directory, rather than reading as empty.
    /// </summary>
    public static JsonElement Parse(string body, string directory, string what)
    {
        try
        {
            return JsonDocument.Parse(body).RootElement.Clone();
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"{directory} answered {what} with something that is not JSON.", exception);
        }
    }
}
