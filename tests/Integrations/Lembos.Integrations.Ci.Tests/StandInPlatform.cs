using System.Net;
using System.Text;

namespace Lembos.Integrations.Ci.Tests;

/// <summary>Answers each request with the next canned response, and keeps what was sent.</summary>
internal sealed class StandInPlatform(params StandInPlatform.Answer[] answers) : HttpMessageHandler
{
    public const string Token = """{"access_token":"token-1","token_type":"Bearer","expires_in":300}""";

    private readonly Queue<Answer> _answers = new(answers);

    public StandInPlatform(params string[] bodies)
        : this([.. bodies.Select(body => new Answer(HttpStatusCode.OK, body))])
    {
    }

    internal sealed record Answer(HttpStatusCode Status, string Body);

    internal sealed record Sent(string Path, string? Authorization, string Body);

    public List<Sent> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new Sent(request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(), body));

        var answer = _answers.Dequeue();
        return new HttpResponseMessage(answer.Status)
        {
            Content = new StringContent(answer.Body, Encoding.UTF8, "application/json")
        };
    }
}
