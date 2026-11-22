using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Lembos.Core.Authorization;

namespace Lembos.IntegrationTests.Orchestrator;

/// <summary>
/// The platform's own machines on a listener of their own, and nothing else there (ADR006, ADR009).
/// </summary>
/// <remarks>
/// Against the running platform, because the listener half is told by the port a connection arrived on, which only a
/// real listener has. Who each schema is served to is asserted on the policies themselves in the Api tests; here it is
/// asserted through the gateway, which is where a leaked key would be tried.
/// </remarks>
[TestClass]
public class InternalListenerTests
{
    public TestContext TestContext { get; set; } = null!;

    private async Task<string> MachineTokenAsync()
    {
        var response = await LembosApp.MachineTokenAsync(
            BuiltInServiceAccounts.ExecutionAgent.ClientId, TestContext.CancellationToken);

        Assert.IsTrue(response.Issued, response.Body);
        return response.AccessToken!;
    }

    private async Task<HttpResponseMessage> AskAsync(HttpClient client, string path, string accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { query = "{ __typename }" }), Encoding.UTF8, "application/json")
        };

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        return await client.SendAsync(request, TestContext.CancellationToken);
    }

    // Why: the gateway publishes the Orchestrator's public listener, so anything that reaches the platform reaches it.
    // Served there, the internal schema would be one stolen machine key away from every run's lifecycle.
    [TestMethod]
    public async Task TheInternalSchema_IsNotServedOnThePublishedOrigin()
    {
        using var response = await AskAsync(LembosApp.OrchestratorClient, "/internal/graphql", await MachineTokenAsync());

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Why: the internal listener is admitted only from the platform's own workloads. A person's tools reaching the public
    // schema there would make it a second way in that nothing published, and nobody watches.
    [TestMethod]
    public async Task ThePublicSchema_IsNotServedOnTheInternalListener()
    {
        using var response = await AskAsync(
            LembosApp.OrchestratorInternalListenerClient, "/graphql", await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken));

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Why: the network boundary alone would let a machine's token run the public writes its role holds from anywhere the
    // ingress answers. Refused by caller, a leaked key is worth nothing there, whatever the network carries.
    [TestMethod]
    public async Task AMachinesToken_IsRefusedOnThePublicSchema()
    {
        using var response = await AskAsync(LembosApp.OrchestratorClient, "/graphql", await MachineTokenAsync());

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Why: the internal schema runs what only the platform may. A person's token reaching the internal listener — through
    // a port-forward, a misdrawn policy — still meets nothing there.
    [TestMethod]
    public async Task APersonsToken_IsRefusedOnTheInternalListener()
    {
        using var response = await AskAsync(
            LembosApp.OrchestratorInternalListenerClient,
            "/internal/graphql",
            await PlatformCalls.GetAdminTokenAsync(TestContext.CancellationToken));

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Why: the state endpoint answers Terraform's backend for every run's state; published, the state of every subject
    // would be one guessed address and one leaked access away from anywhere the ingress answers.
    [TestMethod]
    public async Task TheStateEndpoint_IsNotServedOnThePublishedOrigin()
    {
        using var response = await LembosApp.OrchestratorClient.GetAsync($"/state/{Guid.NewGuid():N}/eu/slot", TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Why: the access a run was handed is the whole of the authority Terraform presents; one the platform did not issue
    // must be told to sign in, which is what Terraform reports as needing auth.
    [TestMethod]
    public async Task TheStateEndpoint_RefusesAnAccessItDidNotIssue()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/state/{Guid.NewGuid():N}/eu/slot");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("lembos:not-an-access")));

        using var response = await LembosApp.OrchestratorInternalListenerClient.SendAsync(request, TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod]
    public async Task AMachinesToken_IsServedOnTheInternalListener()
    {
        using var response = await AskAsync(LembosApp.OrchestratorInternalListenerClient, "/internal/graphql", await MachineTokenAsync());
        var body = await response.Content.ReadAsStringAsync(TestContext.CancellationToken);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, body);
        Assert.Contains("\"__typename\":\"Query\"", body);
    }
}
