using System.Security.Cryptography;
using Lembos.Identity.Server.Configuration;

namespace Lembos.Identity.Server.Tests;

[TestClass]
public class SigningAlgorithmTests
{
    // Why: the algorithm named here is what every token's `alg` header carries. The XML-signature URI for the same
    // algorithm passes every .NET validator in the platform and is refused by any relying party that reads JWS
    // names only — Temporal's web UI refused every ID token as malformed, and nothing here noticed.
    [TestMethod]
    public void TokensAreSignedUnderTheJwsNameRs256()
    {
        // Given
        using var rsa = RSA.Create(2048);
        var config = new OpenIdConnectConfig { SigningPrivateKeyPem = rsa.ExportPkcs8PrivateKeyPem() };

        // When
        var credentials = config.GetSigningCredentials();

        // Then
        Assert.AreEqual("RS256", credentials.Algorithm);
    }
}
