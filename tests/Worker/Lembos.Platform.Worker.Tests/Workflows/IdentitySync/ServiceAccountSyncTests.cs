using System.Net;
using System.Text.Json;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Workflows.IdentitySync;
using Microsoft.Extensions.Logging.Abstractions;
using Temporalio.Testing;

namespace Lembos.Platform.Worker.Tests.Workflows.IdentitySync;

/// <summary>What one run of a service account's Identity sync writes to Identity, and what it reports.</summary>
[TestClass]
public sealed class ServiceAccountSyncTests
{
    private static readonly Guid AccountId = Guid.CreateVersion7();

    private sealed class Identity : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(handler, disposeHandler: false) { BaseAddress = new Uri("http://identity.test/") };
    }

    private static GetServiceAccountForSync_ServiceAccountForSync_Roles_ServiceAccountSyncRole Role(RoleStatus status) =>
        new(Guid.CreateVersion7(), $"{status} role", status, ["catalog.read"]);

    /// <summary>The Orchestrator holding one active account with the given roles, and no credential owed.</summary>
    private static OrchestratorStandIn Holding(
        params GetServiceAccountForSync_ServiceAccountForSync_Roles_ServiceAccountSyncRole[] roles) =>
        new OrchestratorStandIn().Answer(nameof(IOrchestratorInternalClient.GetServiceAccountForSync), () =>
            new GetServiceAccountForSyncResult(new GetServiceAccountForSync_ServiceAccountForSync_ServiceAccountSync(
                AccountId,
                "deploy bot",
                "deploy-bot",
                PrincipalStatus.Active,
                requiresDelegation: false,
                roles,
                [],
                awaitsProvisioning: false,
                credentialIssuedAt: null)));

    // Why: the run's result is what the workflow reports as the roles it carried. Counting the archived roles that the
    // push leaves out says Identity holds roles that grant nothing there.
    [TestMethod]
    public async Task TheRolesReported_AreTheRolesPushed_WithoutTheArchivedOnes()
    {
        var identity = new Identity();
        var orchestrator = Holding(Role(RoleStatus.Active), Role(RoleStatus.Archived), Role(RoleStatus.Active));
        var activities = new IdentitySyncActivities(
            new Clients(identity), orchestrator.Client, NullLogger<IdentitySyncActivities>.Instance);

        var result = await new ActivityEnvironment().RunAsync(() => activities.SyncServiceAccountAsync(AccountId));

        using var pushed = JsonDocument.Parse(identity.Bodies.Single());
        var pushedRoles = pushed.RootElement.GetProperty("roles").GetArrayLength();

        Assert.AreEqual(2, pushedRoles);
        Assert.AreEqual(pushedRoles, result.Roles);
    }
}
