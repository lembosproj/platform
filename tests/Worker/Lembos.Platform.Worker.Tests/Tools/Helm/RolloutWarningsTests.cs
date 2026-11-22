using System.Text.Json.Nodes;
using Lembos.Platform.Worker.Tools.Helm.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Tools.Helm;

/// <summary>What keeps a chart's rollout from starting, said while helm waits (ADR012).</summary>
[TestClass]
public class RolloutWarningsTests
{
    private static readonly DateTimeOffset Began = DateTimeOffset.Parse("2026-11-17T10:00:00Z");

    private const string Rendered = """
        ---
        # Source: web-service/templates/deployment.yaml
        apiVersion: apps/v1
        kind: Deployment
        metadata:
          name: checkout-cart-service-default
        ---
        # Source: web-service/templates/service.yaml
        apiVersion: v1
        kind: Service
        metadata:
          name: checkout-cart-service-default
        """;

    private static JsonObject Event(string kind, string name, string reason, string message, string at) => new()
    {
        ["involvedObject"] = new JsonObject { ["kind"] = kind, ["name"] = name, ["namespace"] = "sandbox-default" },
        ["reason"] = reason,
        ["message"] = message,
        ["lastTimestamp"] = at
    };

    private static JsonObject Events(params JsonObject[] items) => new() { ["items"] = new JsonArray(items) };

    // Why: the reason for the row. A quota refusing every pod read as "waiting for the first output" for ten minutes;
    // said in the log, the reader knows at once why the rollout does not start.
    [TestMethod]
    public void AWarningAboutTheReleasesWorkload_IsSaidOnce()
    {
        // Given
        var workloads = RolloutWarnings.WorkloadsIn(Rendered, "sandbox-default");
        HashSet<string> said = [];
        var refused = Event(
            "ReplicaSet", "checkout-cart-service-default-7d9f6c", "FailedCreate",
            "pods \"checkout-cart-service-default-7d9f6c-x2\" is forbidden: exceeded quota: stamp", "2026-11-17T10:01:00Z");

        // When
        var first = RolloutWarnings.New(Events(refused), workloads, Began, said);
        var again = RolloutWarnings.New(Events((JsonObject)refused.DeepClone()), workloads, Began, said);

        // Then
        Assert.AreSequenceEqual([(Namespace: "sandbox-default", Name: "checkout-cart-service-default")], workloads);
        Assert.AreEqual(
            "Not starting: checkout-cart-service-default — FailedCreate: pods \"checkout-cart-service-default-7d9f6c-x2\" is forbidden: exceeded quota: stamp",
            first.Single());
        Assert.IsEmpty(again);
    }

    // Why: a slot's namespace holds other placements, and a warning raised before this upgrade is about an earlier one.
    // Said here, either would blame this rollout for what it did not do.
    [TestMethod]
    public void AnotherPlacementsWarning_OrAnOlderOne_IsNotSaid()
    {
        // Given
        var workloads = RolloutWarnings.WorkloadsIn(Rendered, "sandbox-default");

        // When
        var lines = RolloutWarnings.New(
            Events(
                Event("Pod", "checkout-checkout-bff-default-5c-a1", "Failed", "ImagePullBackOff", "2026-11-17T10:01:00Z"),
                Event("Pod", "checkout-cart-service-default-7d9f6c-x2", "FailedScheduling", "0/1 nodes are available", "2026-11-17T09:59:00Z")),
            workloads, Began, []);

        // Then
        Assert.IsEmpty(lines);
    }
}
