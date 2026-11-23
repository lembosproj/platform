using Lembos.Orchestrator.Infrastructure.Transcripts;

namespace Lembos.Orchestrator.Application.Tests.Delivery;

[TestClass]
public class AzureBlobTranscriptsConfigTests
{
    private static TranscriptsConfig Container(string container = "lembos", string clientId = "", string accountKey = "") =>
        new()
        {
            Store = TranscriptsConfig.AzureBlobStore,
            AzureBlob = new AzureBlobTranscriptsConfig
            {
                ServiceUrl = "https://acme.blob.core.windows.net",
                Container = container,
                ClientId = clientId,
                AccountKey = accountKey
            }
        };

    [TestMethod]
    public void AContainerInAnAccount_IsAccepted()
    {
        Assert.IsEmpty(Container().Validate());
    }

    // Why: Azure refuses these names only on the first write, when a step's first chunk arrives. Without the check,
    // the Orchestrator would start, and every transcript would be lost until somebody read the logs.
    [TestMethod]
    [DataRow("Transcripts")]
    [DataRow("ab")]
    [DataRow("lembos--transcripts")]
    [DataRow("-lembos")]
    [DataRow("")]
    public void AContainerNameAzureRefuses_IsRefused(string container)
    {
        Assert.Contains(
            problem => problem.Contains("Container", StringComparison.Ordinal),
            Container(container).Validate());
    }

    // Why: with a key, nothing signs in as the identity. The operator who named it would believe the container was
    // reached as that identity, and grant it roles that do nothing.
    [TestMethod]
    public void AKeyAndAnIdentityTogether_AreRefused()
    {
        Assert.Contains(
            problem => problem.Contains("ClientId", StringComparison.Ordinal),
            Container(clientId: "00000000-0000-0000-0000-000000000001", accountKey: "a2V5").Validate());
    }

    [TestMethod]
    public void AnAccountWithoutItsEndpoint_IsRefused()
    {
        var config = Container();
        config.AzureBlob.ServiceUrl = "acme.blob.core.windows.net";

        Assert.Contains(
            problem => problem.Contains("ServiceUrl", StringComparison.Ordinal),
            config.Validate());
    }
}
