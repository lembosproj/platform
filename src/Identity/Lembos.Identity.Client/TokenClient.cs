namespace Lembos.Identity.Client;

/// <summary>
/// The token endpoint of one Identity Server: every grant a Lembos caller uses, and one way to read the answer.
/// </summary>
/// <remarks>
/// No discovery. The endpoint is the issuer's <c>connect/token</c> on every deployment. Fetching the discovery
/// document first would add a second request, and a second thing that can fail, for an address that does not
/// change. That is why none of these callers use OpenIddict's client stack, which also needs a registration per
/// issuer.
/// <para>
/// Cheap, and made for each use over a client from the factory. A long-lived one would keep the DNS resolution of
/// its first connection for the life of the process.
/// </para>
/// </remarks>
/// <param name="http">Sends the request. Its base address is ignored; the endpoint is derived from the issuer.</param>
/// <param name="issuer">
/// The Identity Server's address as it serves it, which is also the audience every assertion names.
/// </param>
/// <param name="clock">Sets the times in the assertions; the system clock when not given.</param>
public sealed class TokenClient(HttpClient http, Uri issuer, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Uri Issuer { get; } = issuer;

    public Uri Endpoint { get; } = new($"{ClientAssertion.AudienceFor(issuer)}/connect/token");

    /// <summary>Asks for a token, and returns the answer whether a token was issued or not.</summary>
    /// <exception cref="HttpRequestException">The server could not be reached.</exception>
    public async Task<TokenResponse> RequestAsync(
        ClientCredential client,
        TokenGrant grant,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(client, grant);
        using var response = await http.SendAsync(request, cancellationToken);

        return await TokenResponse.ReadAsync(response, cancellationToken);
    }

    /// <summary>
    /// The request that <see cref="RequestAsync"/> sends, for a caller that needs to inspect the HTTP exchange itself.
    /// </summary>
    public HttpRequestMessage CreateRequest(ClientCredential client, TokenGrant grant)
    {
        var form = new Dictionary<string, string>(grant.Parameters) { ["grant_type"] = grant.Type };
        client.WriteTo(form, Issuer, _clock.GetUtcNow());

        return new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new FormUrlEncodedContent(form) };
    }
}
