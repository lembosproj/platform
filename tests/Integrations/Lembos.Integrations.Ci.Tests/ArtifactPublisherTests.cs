using System.Net;
using System.Text;

namespace Lembos.Integrations.Ci.Tests;

/// <summary>
/// The program against a stand-in for the platform: what it sends, and what it tells the pipeline back.
/// </summary>
[TestClass]
public class ArtifactPublisherTests
{
    private const string Token = """{"access_token":"token-1","token_type":"Bearer","expires_in":300}""";

    private static readonly string Published = """
        {"data":{"publishArtifact":{"__typename":"ArtifactPayload","errors":[],"artifact":{"__typename":"Artifact","id":"ID","coordinate":"ghcr.io/northwind/apps/order-api@sha256:aaaa","publishedAt":"2026-10-22T10:00:00Z","component":{"__typename":"Component","qualifiedName":"ordering/order-api"}}}}}
        """.Replace("ID", Guid.NewGuid().ToString(), StringComparison.Ordinal);

    private static (PlatformConnection Connection, ArtifactPublication Publication) Inputs(string component)
    {
        var environment = PipelineInputsTests.Complete();
        environment["LEMBOS_COMPONENT"] = component;
        var inputs = new PipelineInputs(environment);
        return (PlatformConnection.Read(inputs)!, ArtifactPublication.Read(inputs));
    }

    [TestMethod]
    public async Task AComponentGivenById_IsPublishedWithTheTokenTheAccountWasIssued()
    {
        // Given
        var componentId = Guid.NewGuid();
        var (connection, publication) = Inputs(componentId.ToString());
        var platform = new StandInPlatform(Token, Published);

        // When
        var artifact = await ArtifactPublisher.PublishAsync(connection, publication, platform, CancellationToken.None);

        // Then
        Assert.AreEqual("ordering/order-api", artifact.Component);
        var graphql = platform.Requests.Single(request => request.Path == "/graphql");
        Assert.AreEqual("Bearer token-1", graphql.Authorization);
        StringAssert.Contains(graphql.Body, componentId.ToString());
        StringAssert.Contains(graphql.Body, "https://github.com/northwind/apps");
        var token = platform.Requests.Single(request => request.Path == "/connect/token");
        StringAssert.Contains(token.Body, "client_assertion_type=urn%3Aietf%3Aparams%3Aoauth%3Aclient-assertion-type%3Ajwt-bearer");
    }

    [TestMethod]
    public async Task AComponentGivenByName_IsResolvedFirst()
    {
        // Given
        var componentId = Guid.NewGuid();
        var (connection, publication) = Inputs("ordering/order-api");
        var resolved = """{"data":{"componentByName":{"__typename":"Component","id":"ID","qualifiedName":"ordering/order-api"}}}"""
            .Replace("ID", componentId.ToString(), StringComparison.Ordinal);
        var platform = new StandInPlatform(Token, resolved, Published);

        // When
        await ArtifactPublisher.PublishAsync(connection, publication, platform, CancellationToken.None);

        // Then
        var calls = platform.Requests.Where(request => request.Path == "/graphql").ToList();
        Assert.AreEqual(2, calls.Count);
        StringAssert.Contains(calls[0].Body, "ordering/order-api");
        StringAssert.Contains(calls[1].Body, componentId.ToString());
    }

    // Why: the brief a team works from is the job log. A failure that said only "publish failed" would leave them
    // reading this repository to find out which permission or group their account lacks.
    [TestMethod]
    public async Task ARefusal_CarriesThePlatformsOwnWords()
    {
        // Given
        var (connection, publication) = Inputs(Guid.NewGuid().ToString());
        var refused = """
            {"data":{"publishArtifact":{"__typename":"ArtifactPayload","artifact":null,"errors":[{"__typename":"RuleViolationError","message":"Artifact 'ghcr.io/x@sha256:1' is already registered to component 'checkout/cart-service'."}]}}}
            """;
        var platform = new StandInPlatform(Token, refused);

        // When
        var failure = await Assert.ThrowsExactlyAsync<PipelineFailure>(
            () => ArtifactPublisher.PublishAsync(connection, publication, platform, CancellationToken.None));

        // Then
        StringAssert.StartsWith(failure.Message, "The platform refused to register");
        StringAssert.Contains(failure.Details.Single(), "already registered to component 'checkout/cart-service'");
        StringAssert.Contains(failure.Details.Single(), "[CONFLICT]");
    }

    // Why: a validation refusal's own message names no field. Without the per-field errors the log says only that
    // something was invalid, and the team guesses which of nine inputs it was.
    [TestMethod]
    public async Task AValidationRefusal_NamesTheFieldAndWhatIsWrongWithIt()
    {
        // Given
        var (connection, publication) = Inputs(Guid.NewGuid().ToString());
        var refused = """
            {"data":{"publishArtifact":{"__typename":"ArtifactPayload","artifact":null,"errors":[{"__typename":"ValidationError","message":"One or more validation errors occurred.","fieldErrors":[{"__typename":"FieldError","field":"Digest","messages":["'Digest' must be a content digest such as 'sha256:<hex>'."]}]}]}}}
            """;
        var platform = new StandInPlatform(Token, refused);

        // When
        var failure = await Assert.ThrowsExactlyAsync<PipelineFailure>(
            () => ArtifactPublisher.PublishAsync(connection, publication, platform, CancellationToken.None));

        // Then
        Assert.AreEqual("Digest: 'Digest' must be a content digest such as 'sha256:<hex>'.", failure.Details[^1]);
    }

    [TestMethod]
    public async Task ATokenRefusal_CarriesTheOAuthError()
    {
        // Given
        var (connection, publication) = Inputs(Guid.NewGuid().ToString());
        var platform = new StandInPlatform(
            new StandInPlatform.Answer(HttpStatusCode.BadRequest,
                """{"error":"invalid_client","error_description":"The specified client credentials are invalid."}"""));

        // When
        var failure = await Assert.ThrowsExactlyAsync<PipelineFailure>(
            () => ArtifactPublisher.PublishAsync(connection, publication, platform, CancellationToken.None));

        // Then
        StringAssert.Contains(failure.Message, "invalid_client — The specified client credentials are invalid.");
        Assert.IsFalse(platform.Requests.Any(request => request.Path == "/graphql"));
    }

    [TestMethod]
    public async Task AnUnknownComponentName_IsRefusedBeforePublishing()
    {
        // Given
        var (connection, publication) = Inputs("ordering/no-such-thing");
        var platform = new StandInPlatform(Token, """{"data":{"componentByName":null}}""");

        // When
        var failure = await Assert.ThrowsExactlyAsync<PipelineFailure>(
            () => ArtifactPublisher.PublishAsync(connection, publication, platform, CancellationToken.None));

        // Then
        StringAssert.StartsWith(failure.Message, "No component is named 'ordering/no-such-thing'.");
        Assert.AreEqual(1, platform.Requests.Count(request => request.Path == "/graphql"));
    }

    /// <summary>Answers each request with the next canned response, and keeps what was sent.</summary>
    private sealed class StandInPlatform(params StandInPlatform.Answer[] answers) : HttpMessageHandler
    {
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
}
