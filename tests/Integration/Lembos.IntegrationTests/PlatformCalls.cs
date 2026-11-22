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
        var response = await LembosApp.Tokens.RequestAsync(
            ClientCredential.Secret("portal", "integration-tests-only"),
            TokenGrant.Password(LembosApp.AdminEmail, LembosApp.AdminPassword, TokenGrant.PlatformScope),
            cancellationToken);

        Assert.IsTrue(response.Issued, response.Body);

        return response.AccessToken!;
    }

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
        SendAsync(LembosApp.OrchestratorClient, "/graphql", accessToken, query, variables, cancellationToken);

    /// <summary>
    /// Runs an operation of the internal schema, on the internal listener, as one of the platform's own machines (ADR009).
    /// </summary>
    internal static Task<JsonElement> InternalGraphQlAsync(
        string accessToken,
        string query,
        object variables,
        CancellationToken cancellationToken) =>
        SendAsync(LembosApp.OrchestratorInternalListenerClient, "/internal/graphql", accessToken, query, variables, cancellationToken);

    private static async Task<JsonElement> SendAsync(
        HttpClient client,
        string path,
        string accessToken,
        string query,
        object variables,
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

        // 200 even for a refusal: GraphQL reports an application error in the body, and a transport failure
        // here would otherwise be reported as whatever the test happened to assert about the payload.
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);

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

        // Cleared either way, so granting twice is one grant and this is safe to call in any order.
        await using var clear = new NpgsqlCommand(
            """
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
}
