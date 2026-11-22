using System.Security.Cryptography;
using System.Text;

namespace Lembos.Core.Authorization;

/// <summary>The RFC 7638 thumbprint of a public key: the one id a key has, on every side that handles it.</summary>
/// <remarks>
/// The Orchestrator, Identity and the Worker all name a key by it, so it is computed here once. It is derived from the
/// key, so the same key uploaded twice is one key.
/// </remarks>
public static class PublicKeyThumbprint
{
    /// <summary>The thumbprint of an RSA public key, base64url.</summary>
    public static string Of(RSA rsa)
    {
        var parameters = rsa.ExportParameters(includePrivateParameters: false);

        return Digest($"{{\"e\":\"{Base64Url(parameters.Exponent!)}\",\"kty\":\"RSA\",\"n\":\"{Base64Url(parameters.Modulus!)}\"}}");
    }

    /// <summary>
    /// The thumbprint of an ECDSA public key on a named curve (<c>P-256</c>, <c>P-384</c>, <c>P-521</c>), base64url.
    /// </summary>
    public static string Of(ECDsa ecdsa, string curve)
    {
        var parameters = ecdsa.ExportParameters(includePrivateParameters: false);

        return Digest($"{{\"crv\":\"{curve}\",\"kty\":\"EC\",\"x\":\"{Base64Url(parameters.Q.X!)}\",\"y\":\"{Base64Url(parameters.Q.Y!)}\"}}");
    }

    /// <summary>Base64url without padding, as JOSE writes every binary value.</summary>
    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // RFC 7638: the SHA-256 of the required members, in lexicographic order, with no whitespace.
    private static string Digest(string canonicalJwk) =>
        Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJwk)));
}
