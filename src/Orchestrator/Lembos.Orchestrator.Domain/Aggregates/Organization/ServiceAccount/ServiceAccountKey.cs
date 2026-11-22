using System.Security.Cryptography;
using Lembos.Core.Authorization;
using Lembos.Orchestrator.Domain.Exceptions;
using Lembos.Orchestrator.Domain.SeedWork;

namespace Lembos.Orchestrator.Domain.Aggregates.Organization.ServiceAccount;

/// <summary>
/// The public half of a key pair that a team's machine signs its client assertions with.
/// </summary>
/// <remarks>
/// Only public material is stored. <see cref="Parse"/> refuses a private key rather than taking its public half,
/// because a private key that reached this platform must be replaced, and accepting it quietly would hide that.
/// </remarks>
public sealed class ServiceAccountKey : ValueObject
{
    private const int MinimumRsaBits = 2048;
    private const string PublicKeyLabel = "PUBLIC KEY";

    /// <summary>
    /// The key's RFC 7638 thumbprint, base64url: its identifier everywhere. Two uploads of one key are one key.
    /// </summary>
    public string KeyId { get; private set; } = null!;

    /// <summary>
    /// The JWS algorithm of an assertion signed with this key: <c>RS256</c>, or <c>ES256</c>/<c>ES384</c>/<c>ES512</c>.
    /// </summary>
    public string Algorithm { get; private set; } = null!;

    /// <summary>The key, as a SubjectPublicKeyInfo PEM.</summary>
    public string PublicKeyPem { get; private set; } = null!;

    public DateTimeOffset AddedAt { get; private set; }

    private ServiceAccountKey() { }

    /// <summary>
    /// Reads a PEM-encoded public key and refuses anything that is not one.
    /// </summary>
    /// <remarks>
    /// Only RSA from 2048 bits and the three NIST curves that the JWS algorithms name, because the server must name an
    /// algorithm for the key. The PEM is exported again, so the stored form is the same whatever whitespace or comments
    /// the upload had.
    /// </remarks>
    public static ServiceAccountKey Parse(string pem, DateTimeOffset addedAt)
    {
        if (string.IsNullOrWhiteSpace(pem))
            throw new OrchestratorDomainException("A public key is required.");

        PemFields fields;

        try
        {
            fields = PemEncoding.Find(pem);
        }
        catch (ArgumentException)
        {
            throw new OrchestratorDomainException(
                "The key is not PEM-encoded. Expected a block between '-----BEGIN PUBLIC KEY-----' and '-----END PUBLIC KEY-----'.");
        }

        var label = pem[fields.Label];

        if (!string.Equals(label, PublicKeyLabel, StringComparison.Ordinal))
        {
            throw new OrchestratorDomainException(label.Contains("PRIVATE", StringComparison.OrdinalIgnoreCase)
                ? "That is a private key. Only the public key is uploaded; the private one stays with the system that signs with it — and this one should now be replaced."
                : $"A '{label}' block is not a public key. Expected '{PublicKeyLabel}' (SubjectPublicKeyInfo).");
        }

        var der = Convert.FromBase64String(pem[fields.Base64Data].ToString());

        if (TryRsa(der, out var rsa))
        {
            using (rsa)
            {
                if (rsa.KeySize < MinimumRsaBits)
                    throw new OrchestratorDomainException($"An RSA key needs at least {MinimumRsaBits} bits; this one has {rsa.KeySize}.");

                return new ServiceAccountKey
                {
                    KeyId = PublicKeyThumbprint.Of(rsa),
                    Algorithm = "RS256",
                    PublicKeyPem = rsa.ExportSubjectPublicKeyInfoPem(),
                    AddedAt = addedAt
                };
            }
        }

        if (TryEcdsa(der, out var ecdsa))
        {
            using (ecdsa)
            {
                var parameters = ecdsa.ExportParameters(includePrivateParameters: false);
                var curve = parameters.Curve.Oid.FriendlyName ?? parameters.Curve.Oid.Value ?? string.Empty;

                var (name, algorithm) = curve switch
                {
                    "nistP256" or "ECDSA_P256" or "1.2.840.10045.3.1.7" => ("P-256", "ES256"),
                    "nistP384" or "ECDSA_P384" or "1.3.132.0.34" => ("P-384", "ES384"),
                    "nistP521" or "ECDSA_P521" or "1.3.132.0.35" => ("P-521", "ES512"),
                    _ => throw new OrchestratorDomainException(
                        $"The curve '{curve}' is not one an assertion can be signed on. Use P-256, P-384 or P-521.")
                };

                return new ServiceAccountKey
                {
                    KeyId = PublicKeyThumbprint.Of(ecdsa, name),
                    Algorithm = algorithm,
                    PublicKeyPem = ecdsa.ExportSubjectPublicKeyInfoPem(),
                    AddedAt = addedAt
                };
            }
        }

        throw new OrchestratorDomainException("The public key is neither RSA nor ECDSA, which are the keys an assertion can be signed with.");
    }

    private static bool TryRsa(byte[] der, out RSA rsa)
    {
        rsa = RSA.Create();

        try
        {
            rsa.ImportSubjectPublicKeyInfo(der, out _);
            return true;
        }
        catch (CryptographicException)
        {
            rsa.Dispose();
            return false;
        }
    }

    private static bool TryEcdsa(byte[] der, out ECDsa ecdsa)
    {
        ecdsa = ECDsa.Create();

        try
        {
            ecdsa.ImportSubjectPublicKeyInfo(der, out _);
            return true;
        }
        catch (CryptographicException)
        {
            ecdsa.Dispose();
            return false;
        }
    }

    public override string ToString() => $"{Algorithm} {KeyId}";

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return KeyId;
    }
}
