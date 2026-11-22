using System.Security.Cryptography;
using System.Text;

namespace Lembos.Integrations.Ci.Tests;

[TestClass]
public class PipelineInputsTests
{
    internal static Dictionary<string, string?> Complete(string? privateKey = null) => new()
    {
        ["LEMBOS_CLIENT_ID"] = "sa-northwind-ci",
        ["LEMBOS_PRIVATE_KEY"] = privateKey ?? RSA.Create(2048).ExportPkcs8PrivateKeyPem(),
        ["LEMBOS_IDENTITY_URL"] = "https://identity.example.test/",
        ["LEMBOS_ORCHESTRATOR_URL"] = "https://api.example.test",
        ["LEMBOS_COMPONENT"] = "ordering/order-api",
        ["LEMBOS_REPOSITORY"] = "ghcr.io/northwind/apps/order-api",
        ["LEMBOS_DIGEST"] = "sha256:" + new string('a', 64),
        ["LEMBOS_SOURCE_REPOSITORY"] = "https://github.com/northwind/apps",
        ["LEMBOS_SOURCE_COMMIT"] = new string('b', 40)
    };

    // Why: the team reads the refusal in a job log, having set inputs and secrets — never the variables. A message
    // naming only LEMBOS_PRIVATE_KEY would send them looking for something their workflow does not contain.
    [TestMethod]
    public void AMissingInput_IsNamedAsTheTeamSetIt()
    {
        // Given
        var environment = Complete();
        environment.Remove("LEMBOS_PRIVATE_KEY");
        environment["LEMBOS_DIGEST"] = "  ";
        var inputs = new PipelineInputs(environment);

        // When
        var connection = PlatformConnection.Read(inputs);
        ArtifactPublication.Read(inputs);

        // Then
        Assert.IsNull(connection);
        Assert.AreSequenceEqual(
        [
            "'private-key' is required (LEMBOS_PRIVATE_KEY is empty).",
            "'digest' is required (LEMBOS_DIGEST is empty)."
        ], [.. inputs.Problems], SequenceOrder.InAnyOrder);
    }

    // Why: a public key imports without complaint and only fails when asked to sign, which would surface as an
    // invalid_client from the token endpoint with nothing saying the wrong half of the pair was pasted.
    [TestMethod]
    public void APublicKey_IsRefusedBeforeAnythingIsSent()
    {
        // Given
        var inputs = new PipelineInputs(Complete(RSA.Create(2048).ExportSubjectPublicKeyInfoPem()));

        // When
        var connection = PlatformConnection.Read(inputs);

        // Then
        Assert.IsNull(connection);
        Assert.StartsWith("'private-key' is not a PEM private key.", inputs.Problems.Single());
    }

    // Why: GitLab masks only a value on one line, so there the key is kept base64-encoded. Refused, the masked
    // variable a team was told to create would fail every run as "not a PEM private key".
    [TestMethod]
    public void AKeyEncodedInBase64_IsReadAsThePem()
    {
        // Given
        var pem = ECDsa.Create(ECCurve.NamedCurves.nistP256).ExportPkcs8PrivateKeyPem();
        var inputs = new PipelineInputs(Complete(Convert.ToBase64String(Encoding.UTF8.GetBytes(pem))));

        // When
        var connection = PlatformConnection.Read(inputs);

        // Then
        Assert.AreEqual(0, inputs.Problems.Count, string.Join(Environment.NewLine, inputs.Problems));
        Assert.IsNotNull(connection);
    }

    [TestMethod]
    public void ARelativeUrl_IsRefused_NamingTheInput()
    {
        // Given
        var environment = Complete();
        environment["LEMBOS_ORCHESTRATOR_URL"] = "api.example.test";
        var inputs = new PipelineInputs(environment);

        // When
        var connection = PlatformConnection.Read(inputs);

        // Then
        Assert.IsNull(connection);
        StringAssert.StartsWith(inputs.Problems.Single(), "'orchestrator-url' must be an absolute");
    }

    [TestMethod]
    public void CompleteInputs_ReadAsAConnectionAndAPublication()
    {
        // Given
        var inputs = new PipelineInputs(Complete());

        // When
        var connection = PlatformConnection.Read(inputs);
        var publication = ArtifactPublication.Read(inputs);

        // Then
        Assert.AreEqual(0, inputs.Problems.Count);
        Assert.IsNotNull(connection);
        Assert.AreEqual("https://identity.example.test/", connection.IdentityUrl.AbsoluteUri);
        Assert.IsNull(publication.ComponentId);
        Assert.IsNull(publication.Tag);
    }

    [TestMethod]
    public void AComponentGivenById_IsNotResolvedByName()
    {
        // Given
        var id = Guid.NewGuid();
        var environment = Complete();
        environment["LEMBOS_COMPONENT"] = id.ToString();

        // When
        var publication = ArtifactPublication.Read(new PipelineInputs(environment));

        // Then
        Assert.AreEqual(id, publication.ComponentId);
    }
}
