using System.Net;
using System.Text;
using Azure.Core;
using Azure.Identity;
using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Workflows.Checks;

/// <summary>
/// An Azure subscription target's own check: a token for Resource Manager, then the subscription read with it, and
/// what Azure answers recorded as what it means.
/// </summary>
[TestClass]
public class AzureSubscriptionProbeTests
{
    private const string SubscriptionId = "8f2c6b1e-3d4a-4f5b-9c7d-1e2f3a4b5c6d";
    private const string ResourceManager = "https://floci-az.acme.test:4578";

    private sealed class SignIn(Exception? refusal = null) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            refusal is null ? new AccessToken("arm-token", DateTimeOffset.UtcNow.AddHours(1)) : throw refusal;

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class Azure(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Answer(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static Task<ProbeResult> CheckAsync(Azure azure, TokenCredential? signIn = null) =>
        AzureSubscriptionProbe.CheckAsync(
            new HttpClient(azure), signIn ?? new SignIn(), "the service principal x", ResourceManager, SubscriptionId,
            CancellationToken.None);

    // Why: a run builds in the subscription through Resource Manager, with the token a sign-in gives; read it the same
    // way, the check finds what the run would.
    [TestMethod]
    public async Task AnEnabledSubscription_IsReachable_ByName()
    {
        // Given
        var azure = new Azure(_ => Answer(HttpStatusCode.OK, $$"""{"subscriptionId":"{{SubscriptionId}}","displayName":"acme-prod","state":"Enabled"}"""));

        // When
        var result = await CheckAsync(azure);

        // Then
        var request = azure.Requests.Single();
        Assert.AreEqual($"{ResourceManager}/subscriptions/{SubscriptionId}?api-version=2022-12-01", request.RequestUri!.ToString());
        Assert.AreEqual("Bearer arm-token", request.Headers.Authorization!.ToString());
        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        Assert.Contains("the subscription acme-prod", result.Message);
    }

    // Why: a principal that signs in and has no role on the subscription would fail every plan; said here, with the
    // least role to give it.
    [TestMethod]
    public async Task ASubscriptionItHasNoRoleOn_IsUnauthorized_NamingTheRoleToGive()
    {
        var azure = new Azure(_ => Answer(HttpStatusCode.Forbidden, """{"error":{"code":"AuthorizationFailed","message":"no"}}"""));

        var result = await CheckAsync(azure);

        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
        Assert.Contains("AuthorizationFailed", result.Message);
        Assert.Contains("Reader", result.Message);
    }

    [TestMethod]
    public async Task ADisabledSubscription_IsMisconfigured_SayingItTakesNothingNew()
    {
        var azure = new Azure(_ => Answer(HttpStatusCode.OK, """{"displayName":"acme-old","state":"Disabled"}"""));

        var result = await CheckAsync(azure);

        Assert.AreEqual(VerificationStatus.Misconfigured, result.Status);
        Assert.Contains("Disabled", result.Message);
    }

    [TestMethod]
    public async Task ASignInEntraRefuses_IsUnauthorized_WithoutAskingResourceManager()
    {
        var azure = new Azure(_ => throw new InvalidOperationException("Nothing is asked after a refused sign-in."));

        var result = await CheckAsync(azure, new SignIn(new AuthenticationFailedException("AADSTS7000215: Invalid client secret.")));

        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
        Assert.Contains("Invalid client secret", result.Message);
        Assert.IsEmpty(azure.Requests);
    }
}
