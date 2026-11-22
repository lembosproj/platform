using System.Security.Cryptography;
using Lembos.Core.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace Lembos.Identity.Server.Infrastructure.Identity;

/// <summary>
/// Public keys as OpenIddict verifies client assertions with them: a JSON Web Key Set, each key under the id it was
/// given or its RFC 7638 thumbprint.
/// </summary>
/// <remarks>
/// One definition for both ways a key reaches this server, from configuration and from the Orchestrator's sync, so
/// the <c>kid</c> an assertion names resolves the same way for both.
/// </remarks>
internal static class ClientKeySets
{
    /// <summary>A set of one key, from a SubjectPublicKeyInfo PEM.</summary>
    /// <exception cref="CryptographicException">The PEM is not an RSA or ECDSA public key.</exception>
    public static JsonWebKeySet Of(string publicKeyPem) => Of([(KeyId: null, PublicKeyPem: publicKeyPem)]);

    /// <summary>A set from several keys, each under the id given or, when none is, its thumbprint.</summary>
    /// <exception cref="CryptographicException">A PEM is not an RSA or ECDSA public key.</exception>
    public static JsonWebKeySet Of(IEnumerable<(string? KeyId, string PublicKeyPem)> keys)
    {
        var set = new JsonWebKeySet();

        foreach (var (keyId, pem) in keys)
        {
            set.Keys.Add(ToJsonWebKey(keyId, pem));
        }

        return set;
    }

    private static JsonWebKey ToJsonWebKey(string? keyId, string publicKeyPem)
    {
        var rsa = RSA.Create();

        try
        {
            rsa.ImportFromPem(publicKeyPem);
            return JsonWebKeyConverter.ConvertFromRSASecurityKey(
                new RsaSecurityKey(rsa) { KeyId = keyId ?? PublicKeyThumbprint.Of(rsa) });
        }
        catch (ArgumentException error)
        {
            // Not PEM at all, which the import reports as an argument rather than a cryptographic failure.
            // Said as the latter, so a caller has one refusal to handle for "this is not a key".
            rsa.Dispose();
            throw new CryptographicException($"Not a PEM-encoded key: {error.Message}", error);
        }
        catch (CryptographicException)
        {
            rsa.Dispose();
        }

        var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(publicKeyPem);

        var curve = ecdsa.ExportParameters(includePrivateParameters: false).Curve.Oid.FriendlyName switch
        {
            "nistP256" or "ECDSA_P256" => "P-256",
            "nistP384" or "ECDSA_P384" => "P-384",
            "nistP521" or "ECDSA_P521" => "P-521",
            var other => throw new CryptographicException($"The curve '{other}' is not one an assertion can be signed on.")
        };

        return JsonWebKeyConverter.ConvertFromECDsaSecurityKey(
            new ECDsaSecurityKey(ecdsa) { KeyId = keyId ?? PublicKeyThumbprint.Of(ecdsa, curve) });
    }
}
