using System.Net;
using System.Text;

namespace Lembos.Platform.Worker.Tests.Workflows.DirectorySync;

/// <summary>
/// A stand-in for a directory's API: routes answered in order, every request kept for assertions.
/// </summary>
/// <remarks>
/// A message handler rather than a local server, as GitHub's mock is: no port, nothing to wait for, and failures
/// a real directory produces only under load — a rate limit, a refused page — happen on demand. Anything no route
/// answers is a 404, which is how a missing group arrives.
/// </remarks>
internal sealed class DirectoryApi : HttpMessageHandler
{
    private readonly List<(Func<HttpRequestMessage, bool> Matches, Func<HttpRequestMessage, HttpResponseMessage> Respond)> _routes = [];

    public List<HttpRequestMessage> Requests { get; } = [];

    /// <summary>Answers requests whose path and query contain <paramref name="fragment"/>.</summary>
    public DirectoryApi On(string fragment, Func<HttpResponseMessage> respond) =>
        On(request => request.RequestUri!.PathAndQuery.Contains(fragment, StringComparison.Ordinal), _ => respond());

    public DirectoryApi On(Func<HttpRequestMessage, bool> matches, Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        _routes.Add((matches, respond));
        return this;
    }

    public HttpClient Client(string? baseAddress = null) =>
        new(this) { BaseAddress = baseAddress is null ? null : new Uri(baseAddress) };

    public static HttpResponseMessage Json(string json, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        foreach (var (name, value) in headers)
            response.Headers.TryAddWithoutValidation(name, value);

        return response;
    }

    public static HttpResponseMessage Status(HttpStatusCode status, params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent("{}") };

        foreach (var (name, value) in headers)
            response.Headers.TryAddWithoutValidation(name, value);

        return response;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);

        var route = _routes.FirstOrDefault(route => route.Matches(request));
        return Task.FromResult(route.Respond?.Invoke(request) ?? Status(HttpStatusCode.NotFound));
    }
}
