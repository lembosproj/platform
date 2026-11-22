using System.Collections.Specialized;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;

namespace Lembos.Identity.Client.Tests;

/// <summary>Answers token requests with whatever the test says, and keeps what was sent.</summary>
internal sealed class StandInIdentity(Func<int, HttpResponseMessage> answer) : HttpMessageHandler
{
    public const string Issuer = "https://identity.lembos.test";

    public StandInIdentity(params string[] bodies)
        : this(index => Json(HttpStatusCode.OK, bodies[Math.Min(index, bodies.Length - 1)]))
    {
    }

    internal sealed record Sent(Uri Uri, NameValueCollection Form, string? Authorization, string Body);

    public List<Sent> Requests { get; } = [];

    /// <summary>Held before answering, so a test can line several callers up behind one request.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    public static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static string Token(string accessToken, int? expiresIn = 300) =>
        expiresIn is { } seconds
            ? $$"""{"access_token":"{{accessToken}}","token_type":"Bearer","expires_in":{{seconds}}}"""
            : $$"""{"access_token":"{{accessToken}}","token_type":"Bearer"}""";

    public TokenClient Client(TimeProvider? clock = null) => new(new HttpClient(this, disposeHandler: false), new Uri(Issuer), clock);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);

        int index;
        lock (Requests)
        {
            Requests.Add(new Sent(request.RequestUri!, HttpUtility.ParseQueryString(body), request.Headers.Authorization?.ToString(), body));
            index = Requests.Count - 1;
        }

        await Gate.WaitAsync(cancellationToken);
        return answer(index);
    }
}

/// <summary>A clock that moves only when told to, for the wall clock and the monotonic one alike.</summary>
internal sealed class StoppedClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 10, 26, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public override long GetTimestamp() => _now.UtcTicks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Reading back what a JWS carries.</summary>
internal static class Jws
{
    public static byte[] Decode(string part) =>
        Convert.FromBase64String(part.Replace('-', '+').Replace('_', '/').PadRight((part.Length + 3) / 4 * 4, '='));

    public static JsonElement Header(string jws) => JsonDocument.Parse(Decode(jws.Split('.')[0])).RootElement;

    public static JsonElement Claims(string jws) => JsonDocument.Parse(Decode(jws.Split('.')[1])).RootElement;

    public static (byte[] Signed, byte[] Signature) Signature(string jws)
    {
        var parts = jws.Split('.');
        return (Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Decode(parts[2]));
    }
}
