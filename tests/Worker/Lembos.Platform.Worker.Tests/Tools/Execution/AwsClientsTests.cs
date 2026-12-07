using Amazon.DynamoDBv2;
using Lembos.Platform.Worker.Tools.Execution.Sessions;

namespace Lembos.Platform.Worker.Tests.Tools.Execution;

[TestClass]
public class AwsClientsTests
{
    // Why: an endpoint from the environment, AWS_ENDPOINT_URL, makes the SDK sign for the environment's default region
    // rather than the client's. A state lock table was then made in that region while Terraform, told the backend's
    // region, asked for it in another, and every plan failed to take its lock.
    [TestMethod]
    public void AClientSignsForItsRegion_WithOrWithoutAnEmulator()
    {
        // Given
        var aws = new AmazonDynamoDBConfig();
        var emulated = new AmazonDynamoDBConfig();

        // When
        AwsClients.Point(aws, emulatorUrl: null, "us-east-1");
        AwsClients.Point(emulated, "https://floci.invalid:4566", "us-east-1");

        // Then
        Assert.AreEqual("us-east-1", aws.RegionEndpoint.SystemName);
        Assert.AreEqual("us-east-1", aws.AuthenticationRegion);
        Assert.AreEqual("https://floci.invalid:4566", emulated.ServiceURL.TrimEnd('/'));
        Assert.AreEqual("us-east-1", emulated.AuthenticationRegion);
    }
}
