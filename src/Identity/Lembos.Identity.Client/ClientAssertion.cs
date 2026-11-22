using System.Text;
using System.Text.Json;
using Lembos.Core.Authorization;

namespace Lembos.Identity.Client;

/// <summary>
/// The <c>private_key_jwt</c> assertion a machine authenticates with (RFC 7523).
/// </summary>
/// <remarks>
/// Written by hand, because a compact JWS over six claims is less code than the JWT stack it would otherwise
/// depend on. The shape is what OpenIddict 7 requires of an assertion: the issuer as audience, the
/// <c>client-authentication+jwt</c> type and a fresh id. It is also what the site documents for a team's own
/// machine, so a pipeline, the Worker and the Portal authenticate the same way.
/// </remarks>
public static class ClientAssertion
{
    public const string AssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    /// <summary>
    /// Short on purpose. An assertion is used once, and its only job is to reach the token endpoint. A long-lived
    /// one would work as a bearer credential if someone captured it. This one is valid for the minutes a request
    /// takes.
    /// </summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// An assertion from <paramref name="clientId"/> for the Identity Server at <paramref name="issuer"/>.
    /// </summary>
    public static string Create(string clientId, Uri issuer, SigningKey key, DateTimeOffset now)
    {
        var header = Encode(new { alg = key.Algorithm, typ = "client-authentication+jwt", kid = key.KeyId });

        var claims = Encode(new
        {
            iss = clientId,
            sub = clientId,
            aud = AudienceFor(issuer),
            jti = Guid.NewGuid().ToString("N"),
            iat = now.ToUnixTimeSeconds(),
            exp = now.Add(Lifetime).ToUnixTimeSeconds()
        });

        var signature = key.Sign(Encoding.ASCII.GetBytes($"{header}.{claims}"));

        return $"{header}.{claims}.{PublicKeyThumbprint.Base64Url(signature)}";
    }

    /// <summary>
    /// The issuer as the operator wrote it, without the trailing slash <see cref="Uri"/> adds to a bare origin.
    /// </summary>
    /// <remarks>
    /// OpenIddict accepts the issuer with or without the slash. The site documents it without one, so a pipeline
    /// that signs by hand and this client send the same value.
    /// </remarks>
    public static string AudienceFor(Uri issuer) => issuer.AbsoluteUri.TrimEnd('/');

    private static string Encode(object part) =>
        PublicKeyThumbprint.Base64Url(JsonSerializer.SerializeToUtf8Bytes(part));
}
