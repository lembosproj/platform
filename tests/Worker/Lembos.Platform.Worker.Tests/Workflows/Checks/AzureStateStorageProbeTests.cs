using System.Net;
using System.Text;
using Azure.Core;
using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Tools.Execution.Sessions;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Workflows.Checks;

/// <summary>
/// An Azure subscription's check, once the subscription is read: the state container it names, read as a run's backend
/// reads it, and never made (ADR018).
/// </summary>
[TestClass]
public class AzureStateStorageProbeTests
{
    private const string Emulator = "https://floci-az.acme.test:4578";

    private static readonly AzureStateStore Store =
        new("00000000-0000-0000-0000-000000000001", "lembos-tfstate", "acmetfstate", "tfstate", "westeurope");

    private static readonly ProbeResult Subscription =
        new(VerificationStatus.Reachable, "Azure let the service principal x into the subscription sandbox.");

    private sealed class SignIn : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class Azure(HttpStatusCode account, HttpStatusCode container, string accountBody = "{}") : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            Calls.Add($"{request.Method} {url}");

            var (status, body) = url.Contains("/providers/Microsoft.Storage/", StringComparison.Ordinal)
                ? (account, accountBody)
                : (container, string.Empty);

            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private static Task<ProbeResult> CheckAsync(Azure azure) =>
        AzureStateStorageProbe.CheckAsync(
            AzureStateStorageApi.For(new HttpClient(azure), new SignIn(), Store, AzureCloud.Public, Emulator),
            Subscription, CancellationToken.None);

    // Why: a backend first lists the container's blobs, a data action no role over the account allows. The container's
    // properties were read instead, which Contributor alone may: a real subscription passed its check and refused init.
    // Listed here from the emulator's blobs, at the emulator's own address, the check shows state there working.
    [TestMethod]
    public async Task AContainerTheRunReads_KeepsTheSubscriptionReachable_AndSaysSo()
    {
        // Given
        var azure = new Azure(HttpStatusCode.OK, HttpStatusCode.OK);

        // When
        var result = await CheckAsync(azure);

        // Then
        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        Assert.Contains("reads its state container acmetfstate/tfstate", result.Message);
        Assert.Contains($"GET {Emulator}/acmetfstate/tfstate?restype=container&comp=list&maxresults=1", azure.Calls);
        Assert.IsTrue(azure.Calls.All(call => call.StartsWith("GET ", StringComparison.Ordinal)));
    }

    // Why: storage missing is made by the first run that keeps its state there; the check says so and makes nothing.
    [TestMethod]
    public async Task StorageNotMadeYet_IsMadeOnFirstUse_AndTheCheckMakesNothing()
    {
        var azure = new Azure(HttpStatusCode.NotFound, HttpStatusCode.NotFound);

        var result = await CheckAsync(azure);

        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        Assert.Contains("made on first use, in westeurope", result.Message);
        Assert.HasCount(1, azure.Calls);
    }

    // Why: no role over a storage account includes reading its blobs; a container a run may not read fails every plan,
    // so the check says which role to give, and where.
    [TestMethod]
    public async Task AContainerTheRunMayNotRead_IsUnauthorized_NamingTheRole()
    {
        var azure = new Azure(HttpStatusCode.OK, HttpStatusCode.Forbidden);

        var result = await CheckAsync(azure);

        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
        Assert.Contains("Storage Blob Data Contributor on storage account acmetfstate", result.Message);
    }
}
