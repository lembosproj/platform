using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Lembos.Identity.Client;
using Npgsql;

namespace Lembos.IntegrationTests;

/// <summary>
/// Signing in as a person, and talking to the Orchestrator as them.
/// </summary>
/// <remarks>
/// Shared because two suites need the same two things and they are the awkward part of both: a subject token
/// for a real account, and a GraphQL call that carries it. Written against raw HTTP rather than the generated
/// client — what these tests assert is what the deployed pair does with a token, so a typed client's own auth
/// wiring would be a third thing in the middle of the evidence.
/// </remarks>
internal static class PlatformCalls
{
    /// <summary>
    /// A user access token for the bootstrap administrator.
    /// </summary>
    /// <remarks>
    /// The password grant, which the fixture enables on the Identity resource for the tests alone — it is the
    /// only way to obtain a token for a person without driving a browser through the authorization-code flow.
    /// </remarks>
    internal static async Task<string> GetAdminTokenAsync(CancellationToken cancellationToken)
    {
        var portal = ClientCredential.Secret("portal", "integration-tests-only");
        var signIn = TokenGrant.Password(LembosApp.AdminEmail, LembosApp.AdminPassword, TokenGrant.PlatformScope);
        var response = await LembosApp.Tokens.RequestAsync(portal, signIn, cancellationToken);

        // The client may ask for 30 tokens a minute, and the whole suite signs in through it.
        if (response.Status is HttpStatusCode.TooManyRequests)
        {
            await WaitOutRefusalAsync(response.RetryAfter, cancellationToken);
            response = await LembosApp.Tokens.RequestAsync(portal, signIn, cancellationToken);
        }

        Assert.IsTrue(response.Issued, response.Body);

        return response.AccessToken!;
    }

    /// <summary>
    /// Waits until a spent budget is whole again. A little longer than asked: <c>Retry-After</c> is rounded down to
    /// whole seconds, so a request sent exactly then may still be refused.
    /// </summary>
    internal static Task WaitOutRefusalAsync(TimeSpan? retryAfter, CancellationToken cancellationToken) =>
        Task.Delay((retryAfter ?? TimeSpan.FromSeconds(60)) + TimeSpan.FromSeconds(2), cancellationToken);

    /// <summary>
    /// Runs a GraphQL operation against the Orchestrator as the holder of <paramref name="accessToken"/>.
    /// </summary>
    /// <returns>
    /// The whole response document — <c>data</c> and <c>errors</c> both. Returned rather than asserted here
    /// because a refusal is an expected outcome in these tests, not a failure of the call.
    /// </returns>
    internal static Task<JsonElement> GraphQlAsync(
        string accessToken,
        string query,
        object variables,
        CancellationToken cancellationToken) =>
        SendAsync(
            LembosApp.OrchestratorClient, "/graphql", accessToken, query, variables, HttpStatusCode.OK, cancellationToken);

    /// <summary>The same, for a request refused whole, which answers with <paramref name="status"/> and no data.</summary>
    internal static Task<JsonElement> RefusedGraphQlAsync(
        string accessToken,
        string query,
        object variables,
        HttpStatusCode status,
        CancellationToken cancellationToken) =>
        SendAsync(LembosApp.OrchestratorClient, "/graphql", accessToken, query, variables, status, cancellationToken);

    /// <summary>
    /// Runs an operation of the internal schema, on the internal listener, as one of the platform's own machines (ADR009).
    /// </summary>
    internal static Task<JsonElement> InternalGraphQlAsync(
        string accessToken,
        string query,
        object variables,
        CancellationToken cancellationToken) =>
        SendAsync(
            LembosApp.OrchestratorInternalListenerClient, "/internal/graphql", accessToken, query, variables,
            HttpStatusCode.OK, cancellationToken);

    private static async Task<JsonElement> SendAsync(
        HttpClient client,
        string path,
        string accessToken,
        string query,
        object variables,
        HttpStatusCode expected,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { query, variables }), Encoding.UTF8, "application/json")
        };

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var response = await client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        // 200 even for most refusals: GraphQL reports an application error in the body, and a transport failure
        // here would otherwise be reported as whatever the test happened to assert about the payload.
        Assert.AreEqual(expected, response.StatusCode, body);

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>
    /// Records or withdraws a person's authorisation of a client, as their consent would have.
    /// </summary>
    /// <remarks>
    /// Written straight into Identity's authorization store, and that is a deliberate stand-in rather than a
    /// shortcut worth hiding. The only way to <em>give</em> this grant is the consent screen — there is no API
    /// for it, because who may act as a person is not an operator's decision to record — and driving a
    /// server-rendered login and consent form from a test would assert the scraping rather than the grant.
    /// <para>
    /// The row is the same one <c>/connect/authorize</c> creates: a permanent, valid authorization for the pair.
    /// Everything under test reads it through OpenIddict's own managers, so what is bypassed here is the prompt
    /// and nothing else.
    /// </para>
    /// </remarks>
    internal static async Task SetConsentAsync(
        Guid subject,
        string clientId,
        bool granted,
        CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(LembosApp.IdentityConnectionString);
        await connection.OpenAsync(cancellationToken);

        await using var application = new NpgsqlCommand(
            """SELECT "Id" FROM "OpenIddictApplications" WHERE "ClientId" = @clientId""", connection);

        application.Parameters.AddWithValue("clientId", clientId);

        var applicationId = await application.ExecuteScalarAsync(cancellationToken) as string
            ?? throw new InvalidOperationException($"No OAuth client is registered as '{clientId}'.");

        // Cleared either way, so granting twice is one grant and this is safe to call in any order. The tokens first:
        // each points at the authorization it was issued under.
        await using var clear = new NpgsqlCommand(
            """
            DELETE FROM "OpenIddictTokens"
            WHERE "Subject" = @subject AND "ApplicationId" = @applicationId;
            DELETE FROM "OpenIddictAuthorizations"
            WHERE "Subject" = @subject AND "ApplicationId" = @applicationId
            """, connection);

        clear.Parameters.AddWithValue("subject", subject.ToString());
        clear.Parameters.AddWithValue("applicationId", applicationId);
        await clear.ExecuteNonQueryAsync(cancellationToken);

        if (!granted)
            return;

        await using var grant = new NpgsqlCommand(
            """
            INSERT INTO "OpenIddictAuthorizations"
                ("Id", "ApplicationId", "CreationDate", "Scopes", "Status", "Subject", "Type")
            VALUES (@id, @applicationId, @createdAt, @scopes, 'valid', @subject, 'permanent')
            """, connection);

        grant.Parameters.AddWithValue("id", Guid.CreateVersion7().ToString());
        grant.Parameters.AddWithValue("applicationId", applicationId);
        grant.Parameters.AddWithValue("createdAt", DateTime.UtcNow);
        grant.Parameters.AddWithValue("scopes", """["platform"]""");
        grant.Parameters.AddWithValue("subject", subject.ToString());

        await grant.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>The error codes a response carries, or empty when it succeeded.</summary>
    internal static IReadOnlyList<string> ErrorCodesOf(JsonElement response) =>
        response.TryGetProperty("errors", out var errors)
            ? [.. errors.EnumerateArray()
                .Select(error => error.TryGetProperty("extensions", out var extensions)
                    && extensions.TryGetProperty("code", out var code)
                        ? code.GetString() ?? string.Empty
                        : string.Empty)]
            : [];

    /// <summary>The error messages a response carries, joined — for putting a refusal's reason in an assert.</summary>
    internal static string ErrorMessagesOf(JsonElement response) =>
        response.TryGetProperty("errors", out var errors)
            ? string.Join(
                " | ",
                errors.EnumerateArray().Select(error =>
                    error.TryGetProperty("message", out var message) ? message.GetString() : null))
            : string.Empty;

    /// <summary>
    /// The <c>__typename</c> of every refusal in every mutation payload a response carries, or empty when none
    /// was refused there.
    /// </summary>
    /// <remarks>
    /// Read from every field of <c>data</c>, so a document that aliases many mutations is read whole. Only the refusals
    /// a caller acts on come back in a payload (ADR009); a mutation refused because of who asks (not signed in, not
    /// allowed) has a null <c>data</c> and is read with <see cref="ErrorCodesOf"/>.
    /// </remarks>
    internal static IReadOnlyList<string> PayloadErrorsOf(JsonElement response) =>
        response.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
            ? [.. data.EnumerateObject()
                .Where(field => field.Value.ValueKind == JsonValueKind.Object
                    && field.Value.TryGetProperty("errors", out var errors)
                    && errors.ValueKind == JsonValueKind.Array)
                .SelectMany(field => field.Value.GetProperty("errors").EnumerateArray())
                .Select(error => error.TryGetProperty("__typename", out var type)
                    ? type.GetString() ?? string.Empty
                    : string.Empty)]
            : [];

    /// <summary>
    /// Asserts that every mutation in <paramref name="response"/> was made: no GraphQL error, and no refusal in
    /// any payload.
    /// </summary>
    /// <remarks>
    /// Both, because invalid input, a broken rule, a missing subject and a lost race answer in the payload and
    /// leave the response's own <c>errors</c> out (ADR009). Checking the response alone would pass a change
    /// that was never made.
    /// </remarks>
    internal static void AssertMade(JsonElement response, string? because = null)
    {
        var message = because is null ? response.ToString() : $"{because}: {response}";

        Assert.IsEmpty(ErrorCodesOf(response), message);
        Assert.IsEmpty(PayloadErrorsOf(response), message);
    }
}
