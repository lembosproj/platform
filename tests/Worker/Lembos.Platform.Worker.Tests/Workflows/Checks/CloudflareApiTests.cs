using System.Net;
using System.Text;
using Lembos.Core.Infrastructure;
using Lembos.Platform.Worker.Workflows.Checks.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Workflows.Checks;

/// <summary>
/// A Cloudflare token's own check: asked of the account or the user that owns it, and Cloudflare's answer recorded as
/// what it means.
/// </summary>
[TestClass]
public class CloudflareApiTests
{
    private const string Account = "https://api.cloudflare.com/client/v4/accounts/023e105f4ecef8ad9ca31a8372d0c353";
    private const string User = "https://api.cloudflare.com/client/v4/user";

    private sealed class Cloudflare(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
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

    private static Task<ProbeResult> VerifyAsync(Cloudflare cloudflare, string owner) =>
        CloudflareApi.VerifyTokenAsync(new HttpClient(cloudflare), owner, "cf-token", CancellationToken.None);

    private const string Active =
        """{"success":true,"errors":[],"result":{"id":"ed17574386854bf78a67040be0a770b0","status":"active","expires_on":"2027-01-01T00:00:00Z"}}""";

    private static HttpResponseMessage Refused() => Answer(HttpStatusCode.Forbidden,
        """{"success":false,"errors":[{"code":9109,"message":"Unauthorized to access requested resource"}]}""");

    /// <summary>Verified as active; the token's own details and its owner's answered as given.</summary>
    private static HttpResponseMessage Verified(
        HttpRequestMessage request, HttpResponseMessage owner, HttpResponseMessage? details = null) =>
        request.RequestUri!.AbsolutePath switch
        {
            var path when path.EndsWith("/tokens/verify", StringComparison.Ordinal) => Answer(HttpStatusCode.OK, Active),
            var path when path.Contains("/tokens/", StringComparison.Ordinal) => details ?? Refused(),
            _ => owner
        };

    // Why: an account's token is not verified at the user's endpoint, nor a user's at an account's; asking anywhere but
    // where its credential says would refuse a good token.
    [TestMethod]
    public async Task AnActiveToken_IsAskedAtItsOwner_AndAcceptedUntilItExpires()
    {
        // Given
        var cloudflare = new Cloudflare(request => Verified(request, Answer(HttpStatusCode.OK,
            """{"success":true,"errors":[],"result":{"id":"023e105f4ecef8ad9ca31a8372d0c353","name":"Acme"}}""")));

        // When
        var result = await VerifyAsync(cloudflare, Account);

        // Then
        var verify = cloudflare.Requests[0];
        Assert.AreEqual($"{Account}/tokens/verify", verify.RequestUri!.ToString());
        Assert.AreEqual("Bearer cf-token", verify.Headers.Authorization!.ToString());
        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        Assert.Contains("until 2027-01-01 00:00 UTC", result.Message);
    }

    // Why: a token id says nothing to a reader; the account a token belongs to, or the person it was made by, does.
    [TestMethod]
    public async Task AnAccountsToken_IsTheAccountByName_AndAUsersToken_TheUsersEmail()
    {
        // Given
        var account = new Cloudflare(request => Verified(request, Answer(HttpStatusCode.OK,
            """{"success":true,"errors":[],"result":{"id":"023e105f4ecef8ad9ca31a8372d0c353","name":"Acme"}}""")));
        var user = new Cloudflare(request => Verified(request, Answer(HttpStatusCode.OK,
            """{"success":true,"errors":[],"result":{"id":"7c5dae5552338874e5053f2534d2767a","email":"jane@acme.test"}}""")));

        // When
        var byAccount = await VerifyAsync(account, Account);
        var byUser = await VerifyAsync(user, User);

        // Then
        Assert.AreEqual("Acme", byAccount.AuthenticatedAs);
        Assert.Contains("for the account Acme", byAccount.Message);
        Assert.AreEqual("jane@acme.test", byUser.AuthenticatedAs);
        CollectionAssert.Contains(user.Requests.Select(request => request.RequestUri!.ToString()).ToList(), User);
    }

    // Why: the name its maker gave a token says what it is for, where its id says nothing; read where the token may.
    [TestMethod]
    public async Task ATokenThatMayReadItsOwnDetails_IsNamed_BesideItsOwner()
    {
        // Given
        var cloudflare = new Cloudflare(request => Verified(
            request,
            Answer(HttpStatusCode.OK, """{"success":true,"errors":[],"result":{"id":"023e105f4ecef8ad9ca31a8372d0c353","name":"Acme"}}"""),
            Answer(HttpStatusCode.OK, """{"success":true,"errors":[],"result":{"id":"ed17574386854bf78a67040be0a770b0","name":"dns deploy"}}""")));

        // When
        var result = await VerifyAsync(cloudflare, Account);

        // Then
        CollectionAssert.Contains(
            cloudflare.Requests.Select(request => request.RequestUri!.ToString()).ToList(),
            $"{Account}/tokens/ed17574386854bf78a67040be0a770b0");
        Assert.AreEqual("dns deploy (Acme)", result.AuthenticatedAs);
        Assert.Contains("the token 'dns deploy' as active", result.Message);
    }

    // Why: reading the token's name or its owner's needs a permission a token for DNS alone does not have. Refused
    // there, the token is still accepted, and its own id says which it is.
    [TestMethod]
    public async Task AnOwnerTheTokenMayNotRead_LeavesItAccepted_AsItsOwnId()
    {
        // Given
        var cloudflare = new Cloudflare(request => Verified(request, Refused()));

        // When
        var result = await VerifyAsync(cloudflare, User);

        // Then
        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        Assert.AreEqual("ed17574386854bf78a67040be0a770b0", result.AuthenticatedAs);
        Assert.DoesNotContain(", for ", result.Message);
    }

    // Why: Cloudflare says why it refused, and the likeliest reason a good token is refused is that it is owned by the
    // other kind of owner — so both are said.
    [TestMethod]
    public async Task ARefusedToken_IsUnauthorized_InCloudflaresWords_AndNamesTheOtherOwner()
    {
        // Given
        var cloudflare = new Cloudflare(_ => Answer(HttpStatusCode.Unauthorized,
            """{"success":false,"errors":[{"code":1000,"message":"Invalid API Token"}],"result":null}"""));

        // When
        var result = await VerifyAsync(cloudflare, User);

        // Then
        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
        Assert.Contains("1000 Invalid API Token", result.Message);
        Assert.Contains("owned by an account", result.Message);
    }

    [TestMethod]
    public async Task ATokenCloudflareHoldsAsExpired_IsUnauthorized()
    {
        // Given
        var cloudflare = new Cloudflare(_ => Answer(HttpStatusCode.OK,
            """{"success":true,"errors":[],"result":{"id":"ed17574386854bf78a67040be0a770b0","status":"expired"}}"""));

        // When
        var result = await VerifyAsync(cloudflare, User);

        // Then
        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
        Assert.Contains("as expired", result.Message);
    }

    [TestMethod]
    public async Task CloudflareNotAnswering_IsUnreachable()
    {
        // Given
        var cloudflare = new Cloudflare(_ => throw new HttpRequestException("No such host is known."));

        // When
        var result = await VerifyAsync(cloudflare, User);

        // Then
        Assert.AreEqual(VerificationStatus.Unreachable, result.Status);
    }

    // ── A Cloudflare account target's own check ──

    private const string AccountId = "023e105f4ecef8ad9ca31a8372d0c353";

    private static Task<ProbeResult> CheckAsync(Cloudflare cloudflare) =>
        CloudflareApi.CheckAccountAsync(new HttpClient(cloudflare), AccountId, "cf-token", CancellationToken.None);

    // Why: the account is what every resource a module builds lands in; a token that may read it says so by name.
    [TestMethod]
    public async Task ATokenThatMayReadTheAccount_ReachesIt_ByName()
    {
        // Given
        var cloudflare = new Cloudflare(_ => Answer(HttpStatusCode.OK,
            """{"success":true,"errors":[],"result":{"id":"023e105f4ecef8ad9ca31a8372d0c353","name":"Acme"}}"""));

        // When
        var result = await CheckAsync(cloudflare);

        // Then
        Assert.AreEqual($"{CloudflareApi.ApiUrl}/accounts/{AccountId}", cloudflare.Requests.Single().RequestUri!.ToString());
        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        Assert.Contains("into the account Acme", result.Message);
    }

    // Why: a token for zones alone may not read its account, and is no less a token for it: the zones it sees there
    // are what it reaches.
    [TestMethod]
    public async Task ATokenForZonesAlone_ReachesTheAccountsZonesItSees()
    {
        // Given
        var cloudflare = new Cloudflare(request => request.RequestUri!.AbsolutePath.EndsWith("/zones", StringComparison.Ordinal)
            ? Answer(HttpStatusCode.OK,
                """{"success":true,"errors":[],"result":[{"name":"acme.test"},{"name":"acme.dev"}],"result_info":{"total_count":2}}""")
            : Answer(HttpStatusCode.Forbidden,
                """{"success":false,"errors":[{"code":9109,"message":"Unauthorized to access requested resource"}]}"""));

        // When
        var result = await CheckAsync(cloudflare);

        // Then
        Assert.AreEqual($"account.id={AccountId}&per_page=5", cloudflare.Requests[1].RequestUri!.Query.TrimStart('?'));
        Assert.AreEqual(VerificationStatus.Reachable, result.Status);
        Assert.Contains("2 zones of account", result.Message);
        Assert.Contains("acme.test, acme.dev", result.Message);
    }

    // Why: a token that may neither read the account nor see a zone in it cannot be told from one made for another
    // account, so it is refused, saying what to give it.
    [TestMethod]
    public async Task ATokenThatSeesNothingOfTheAccount_IsUnauthorized_SayingWhatToGiveIt()
    {
        // Given
        var cloudflare = new Cloudflare(request => request.RequestUri!.AbsolutePath.EndsWith("/zones", StringComparison.Ordinal)
            ? Answer(HttpStatusCode.OK, """{"success":true,"errors":[],"result":[],"result_info":{"total_count":0}}""")
            : Answer(HttpStatusCode.Forbidden,
                """{"success":false,"errors":[{"code":9109,"message":"Unauthorized to access requested resource"}]}"""));

        // When
        var result = await CheckAsync(cloudflare);

        // Then
        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
        Assert.Contains("Zone Read", result.Message);
    }

    [TestMethod]
    public async Task ATokenCloudflareDoesNotAccept_IsUnauthorized_WithoutListingZones()
    {
        // Given
        var cloudflare = new Cloudflare(_ => Answer(HttpStatusCode.Unauthorized,
            """{"success":false,"errors":[{"code":10000,"message":"Authentication error"}]}"""));

        // When
        var result = await CheckAsync(cloudflare);

        // Then
        Assert.HasCount(1, cloudflare.Requests);
        Assert.AreEqual(VerificationStatus.Unauthorized, result.Status);
        Assert.Contains("10000 Authentication error", result.Message);
    }

    [TestMethod]
    public async Task AnActiveToken_SaysWhenItExpires()
    {
        // Given
        var cloudflare = new Cloudflare(request => Verified(request, Refused()));

        // When
        var result = await VerifyAsync(cloudflare, User);

        // Then
        Assert.AreEqual(DateTimeOffset.Parse("2027-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture), result.ExpiresAt);
    }
}
