using System.Security.Cryptography;
using Lembos.Core.Authorization;

namespace Lembos.Identity.Client.Tests;

/// <summary>
/// The key a machine signs with, and the assertion it authenticates with.
/// </summary>
[TestClass]
public class ClientAssertionTests
{
    private static readonly Uri Issuer = new("https://identity.lembos.test/");

    // Why: Identity verifies the signature with the public half it registered, under the key's thumbprint, and
    // refuses anything whose audience is not the issuer or whose type is not the one RFC 7523 bis names. Every
    // one of those is a field this client writes, and a wrong one is refused as invalid_client with no hint of
    // which.
    [TestMethod]
    public void AnAssertion_IsSignedByTheKey_NamesIt_AndAddressesTheIssuer()
    {
        // Given
        using var rsa = RSA.Create(2048);
        var key = SigningKey.FromPem(rsa.ExportPkcs8PrivateKeyPem());
        var now = DateTimeOffset.UtcNow;

        // When
        var assertion = ClientAssertion.Create("execution-agent", Issuer, key, now);

        // Then
        Assert.HasCount(3, assertion.Split('.'));

        var header = Jws.Header(assertion);
        Assert.AreEqual("RS256", header.GetProperty("alg").GetString());
        Assert.AreEqual("client-authentication+jwt", header.GetProperty("typ").GetString());
        Assert.AreEqual(PublicKeyThumbprint.Of(rsa), header.GetProperty("kid").GetString());

        var claims = Jws.Claims(assertion);
        Assert.AreEqual("execution-agent", claims.GetProperty("iss").GetString());
        Assert.AreEqual("execution-agent", claims.GetProperty("sub").GetString());
        Assert.AreEqual("https://identity.lembos.test", claims.GetProperty("aud").GetString());
        Assert.AreEqual(now.ToUnixTimeSeconds(), claims.GetProperty("iat").GetInt64());
        Assert.AreEqual(now.Add(ClientAssertion.Lifetime).ToUnixTimeSeconds(), claims.GetProperty("exp").GetInt64());
        Assert.IsFalse(string.IsNullOrEmpty(claims.GetProperty("jti").GetString()));

        var (signed, signature) = Jws.Signature(assertion);
        Assert.IsTrue(rsa.VerifyData(signed, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    // Why: a team may register an ECDSA public key it generated itself, and Identity verifies a JWS signature as
    // r and s side by side. .NET also writes DER, which would verify locally and be refused by the server; the
    // algorithm has to follow the curve, or the header names a hash the signature was not made with.
    [TestMethod]
    [DataRow("P-256", "ES256", "SHA256")]
    [DataRow("P-384", "ES384", "SHA384")]
    [DataRow("P-521", "ES512", "SHA512")]
    public void AnEcdsaAssertion_IsSignedForItsCurve(string curve, string algorithm, string hash)
    {
        // Given
        using var ecdsa = ECDsa.Create(curve switch
        {
            "P-256" => ECCurve.NamedCurves.nistP256,
            "P-384" => ECCurve.NamedCurves.nistP384,
            _ => ECCurve.NamedCurves.nistP521
        });
        var key = SigningKey.FromPem(ecdsa.ExportPkcs8PrivateKeyPem());

        // When
        var assertion = ClientAssertion.Create("ci-northwind", Issuer, key, DateTimeOffset.UtcNow);

        // Then
        var header = Jws.Header(assertion);
        Assert.AreEqual(algorithm, header.GetProperty("alg").GetString());
        Assert.AreEqual(PublicKeyThumbprint.Of(ecdsa, curve), header.GetProperty("kid").GetString());

        var (signed, signature) = Jws.Signature(assertion);
        Assert.IsTrue(ecdsa.VerifyData(
            signed, signature, new HashAlgorithmName(hash), DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    // Why: an assertion is single-use. Two for the same request must not be the same token, or a captured one
    // could be replayed inside its lifetime by anyone who saw it.
    [TestMethod]
    public void TwoAssertions_AreNeverTheSame()
    {
        // Given
        using var rsa = RSA.Create(2048);
        var key = SigningKey.FromPem(rsa.ExportPkcs8PrivateKeyPem());
        var now = DateTimeOffset.UtcNow;

        // When
        var first = ClientAssertion.Create("execution-agent", Issuer, key, now);
        var second = ClientAssertion.Create("execution-agent", Issuer, key, now);

        // Then
        Assert.AreNotEqual(first, second);
    }

    // Why: the audience is compared with the issuer as Identity serves it. An issuer under a path keeps its path,
    // and the slash Uri appends to a bare origin is not part of the value the site tells a team to send.
    [TestMethod]
    [DataRow("https://identity.lembos.test/", "https://identity.lembos.test")]
    [DataRow("https://identity.lembos.test", "https://identity.lembos.test")]
    [DataRow("https://lembos.test/identity/", "https://lembos.test/identity")]
    public void TheAudience_IsTheIssuer(string issuer, string audience) =>
        Assert.AreEqual(audience, ClientAssertion.AudienceFor(new Uri(issuer)));

    // Why: a public key imports as readily as a private one and only fails when asked to sign — at the token
    // endpoint, as an invalid_client that does not say the wrong half of the pair was pasted.
    [TestMethod]
    public void APublicKey_IsRefusedWhenRead()
    {
        using var rsa = RSA.Create(2048);
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        var rsaFailure = Assert.ThrowsExactly<CryptographicException>(
            () => SigningKey.FromPem(rsa.ExportSubjectPublicKeyInfoPem()));
        var ecdsaFailure = Assert.ThrowsExactly<CryptographicException>(
            () => SigningKey.FromPem(ecdsa.ExportSubjectPublicKeyInfoPem()));

        StringAssert.Contains(rsaFailure.Message, "public key");
        StringAssert.Contains(ecdsaFailure.Message, "public key");
    }

    // Why: what a caller is told is a CryptographicException, whatever was pasted. Text that is not PEM at all
    // surfaces from .NET as an ArgumentException, and a caller catching the one would miss the other.
    [TestMethod]
    [DataRow("not a key")]
    [DataRow("-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----")]
    public void SomethingThatIsNotAKey_IsRefusedWhenRead(string pem) =>
        Assert.ThrowsExactly<CryptographicException>(() => SigningKey.FromPem(pem));

    // Why: OpenSSL writes the PKCS#1 and SEC 1 forms as readily as PKCS#8, and a team generating its own pair is
    // as likely to hold one as the other.
    [TestMethod]
    public void TheTraditionalPemForms_AreRead()
    {
        using var rsa = RSA.Create(2048);
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        Assert.AreEqual("RS256", SigningKey.FromPem(rsa.ExportRSAPrivateKeyPem()).Algorithm);
        Assert.AreEqual("ES256", SigningKey.FromPem(ecdsa.ExportECPrivateKeyPem()).Algorithm);
    }
}
