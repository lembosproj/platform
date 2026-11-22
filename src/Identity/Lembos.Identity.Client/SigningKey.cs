using System.Security.Cryptography;
using Lembos.Core.Authorization;

namespace Lembos.Identity.Client;

/// <summary>
/// The private key a client signs its assertions with. Identity holds only the public half.
/// </summary>
/// <remarks>
/// RSA or ECDSA, because Identity verifies either. The keys that the platform creates are RSA, and a team may give
/// its account an ECDSA public key that it generated itself. The algorithm follows from the key rather than being
/// chosen, so an assertion cannot name an algorithm that its key does not produce.
/// </remarks>
public sealed class SigningKey
{
    private readonly RSA? _rsa;
    private readonly ECDsa? _ecdsa;
    private readonly HashAlgorithmName _hash;

    private SigningKey(RSA rsa)
    {
        _rsa = rsa;
        _hash = HashAlgorithmName.SHA256;
        Algorithm = "RS256";
        KeyId = PublicKeyThumbprint.Of(rsa);
    }

    private SigningKey(ECDsa ecdsa, EcCurve curve)
    {
        _ecdsa = ecdsa;
        _hash = curve.Hash;
        Algorithm = curve.Algorithm;
        KeyId = PublicKeyThumbprint.Of(ecdsa, curve.Name);
    }

    /// <summary>
    /// The RFC 7638 thumbprint of the public half. Identity registered the key under this id, and an assertion
    /// names it as its <c>kid</c>.
    /// </summary>
    public string KeyId { get; }

    /// <summary>The JWS algorithm: <c>RS256</c>, or <c>ES256</c>, <c>ES384</c> or <c>ES512</c> by curve.</summary>
    public string Algorithm { get; }

    /// <summary>Reads a PEM private key: PKCS#8, or the PKCS#1 and SEC 1 forms OpenSSL also writes.</summary>
    /// <exception cref="CryptographicException">
    /// The PEM is not an RSA or ECDSA key, is on a curve an assertion cannot be signed on, or is a public key.
    /// </exception>
    public static SigningKey FromPem(string privateKeyPem)
    {
        // RSA first, and anything it cannot read is offered to ECDSA: an ECDSA key arrives either under a SEC 1
        // label RSA does not know or as PKCS#8 naming another algorithm, and the two refuse it differently.
        var rsa = RSA.Create();

        if (Imports(rsa, privateKeyPem, out _))
        {
            RequirePrivate(rsa);
            return new SigningKey(rsa);
        }

        var ecdsa = ECDsa.Create();

        if (!Imports(ecdsa, privateKeyPem, out var problem))
            throw new CryptographicException($"Not an RSA or ECDSA key in PEM: {problem}");

        if (EcCurve.Of(ecdsa) is not { } curve)
        {
            ecdsa.Dispose();
            throw new CryptographicException("The key's curve is not one an assertion can be signed on: P-256, P-384 or P-521.");
        }

        RequirePrivate(ecdsa);
        return new SigningKey(ecdsa, curve);
    }

    /// <summary>A JWS signature over <paramref name="data"/>, in the form RFC 7518 gives the algorithm.</summary>
    internal byte[] Sign(byte[] data) => _rsa is not null
        ? _rsa.SignData(data, _hash, RSASignaturePadding.Pkcs1)
        // r and s side by side (RFC 7518 §3.4). DER is the other encoding .NET writes, and Identity refuses it.
        : _ecdsa!.SignData(data, _hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    private static bool Imports(AsymmetricAlgorithm key, string pem, out string? problem)
    {
        try
        {
            key.ImportFromPem(pem);
            problem = null;
            return true;
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException)
        {
            key.Dispose();
            problem = error.Message;
            return false;
        }
    }

    // A public key imports as readily as a private one and only fails when asked to sign — at the token endpoint,
    // as an invalid_client that says nothing about which half was supplied.
    private static void RequirePrivate(AsymmetricAlgorithm key)
    {
        try
        {
            _ = key switch
            {
                RSA rsa => (object)rsa.ExportParameters(includePrivateParameters: true),
                ECDsa ecdsa => ecdsa.ExportParameters(includePrivateParameters: true),
                _ => throw new CryptographicException($"Not a key type an assertion can be signed with: {key.GetType().Name}.")
            };
        }
        catch (Exception error) when (error is ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new CryptographicException("A public key, where the private half is needed to sign.", error);
        }
    }

    private sealed record EcCurve(string Name, string Algorithm, HashAlgorithmName Hash)
    {
        // By OID first, because the friendly name differs between the platforms' cryptography libraries.
        public static EcCurve? Of(ECDsa ecdsa) =>
            ecdsa.ExportParameters(includePrivateParameters: false).Curve.Oid switch
            {
                { Value: "1.2.840.10045.3.1.7" } or { FriendlyName: "nistP256" or "ECDSA_P256" } =>
                    new EcCurve("P-256", "ES256", HashAlgorithmName.SHA256),
                { Value: "1.3.132.0.34" } or { FriendlyName: "nistP384" or "ECDSA_P384" } =>
                    new EcCurve("P-384", "ES384", HashAlgorithmName.SHA384),
                { Value: "1.3.132.0.35" } or { FriendlyName: "nistP521" or "ECDSA_P521" } =>
                    new EcCurve("P-521", "ES512", HashAlgorithmName.SHA512),
                _ => null
            };
    }
}
