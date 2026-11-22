using System.Net;
using System.Text;
using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Workflows.Checks;

/// <summary>
/// A GCP project target's own check: the project read from Resource Manager with the session's token, and what Google
/// answers recorded as what it means (ADR018).
/// </summary>
[TestClass]
public class GcpProjectProbeTests
{
    private const string Who = "the service account deploy@acme-sandbox.iam.gserviceaccount.com";

    private static readonly GcpProjectPlace Emulated = new("acme-sandbox", "googleapis.com", "https://floci-gcp.acme.test:4588");

    private sealed class Google(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static Task<ProbeResult> CheckAsync(Google google, GcpProjectPlace? project = null) =>
        GcpProjectProbe.CheckAsync(new HttpClient(google), "gcp-token", Who, project ?? Emulated, CancellationToken.None);

    // Why: a project a run can read is the one thing its provider needs to start. Read at the emulator where the project
    // has one, with the token a run is handed, the check shows the session works there.
    [TestMethod]
    public async Task AProjectTheTokenReads_IsReachable_ByItsName_AtItsEmulator()
    {
        // Given
        var google = new Google(HttpStatusCode.OK, """{"projectId":"acme-sandbox","name":"Acme Sandbox","lifecycleState":"ACTIVE"}""");

        // When
        var result = await CheckAsync(google);

        // Then
        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        Assert.Contains("into the project Acme Sandbox", result.Message);
        var asked = google.Requests.Single();
        Assert.AreEqual("https://floci-gcp.acme.test:4588/v1/projects/acme-sandbox", asked.RequestUri!.AbsoluteUri);
        Assert.AreEqual("Bearer gcp-token", asked.Headers.Authorization!.ToString());
    }

    // Why: a sovereign cloud serves Resource Manager under its own domain; asked at Google's, its projects would be unknown.
    [TestMethod]
    public async Task AProjectInASovereignCloud_IsReadInItsUniverse()
    {
        var google = new Google(HttpStatusCode.OK, """{"projectId":"acme-sandbox","lifecycleState":"ACTIVE"}""");

        await CheckAsync(google, new GcpProjectPlace("acme-sandbox", "apis-tpczero.goog", EmulatorUrl: null));

        Assert.AreEqual("https://cloudresourcemanager.apis-tpczero.goog/v1/projects/acme-sandbox", google.Requests.Single().RequestUri!.AbsoluteUri);
    }

    // Why: Google answers a project the account may not see as it answers one that does not exist. The refusal says both,
    // and the role to give, so a person fixes the right thing.
    [TestMethod]
    public async Task AProjectTheAccountMayNotRead_IsUnauthorized_NamingARoleThatReadsIt()
    {
        var google = new Google(
            HttpStatusCode.Forbidden, """{"error":{"code":403,"message":"The caller does not have permission"}}""");

        var result = await CheckAsync(google);

        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
        Assert.Contains("or it does not exist", result.Message);
        Assert.Contains("Browser or Viewer", result.Message);
        Assert.Contains("does not have permission", result.Message);
    }

    // Why: a project its owner asked to delete takes no new resources; reachable it would read as fine until every apply
    // failed.
    [TestMethod]
    public async Task AProjectGoingAway_IsMisconfigured_SayingSo()
    {
        var google = new Google(HttpStatusCode.OK, """{"projectId":"acme-sandbox","lifecycleState":"DELETE_REQUESTED"}""");

        var result = await CheckAsync(google);

        Assert.AreEqual(VerificationStatus.Misconfigured, result.Status);
        Assert.Contains("is delete requested", result.Message);
    }
}
