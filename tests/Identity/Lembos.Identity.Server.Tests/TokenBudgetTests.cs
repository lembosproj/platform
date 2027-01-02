using System.Net;
using System.Threading.RateLimiting;
using Lembos.Core.Configuration;
using Lembos.Identity.Server.Configuration;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Lembos.Identity.Server.Tests;

/// <summary>
/// Which token requests spend which budget: what Identity issued is redeemed freely and its failures counted, while
/// every other grant spends the address's and the client's budgets as it always did (see ADR006).
/// </summary>
[TestClass]
public class TokenBudgetTests
{
    private const string Portal = "portal";
    private const string TokenExchange = "urn:ietf:params:oauth:grant-type:token-exchange";

    // Why: every sign-in to the Portal ends with the portal client exchanging its code at Identity, from the Portal's
    // address. Spending the client's budget of 30 a minute, the 31st person to sign in within a minute was refused.
    [TestMethod]
    public void ManySignInsThroughThePortal_SpendNoBudget()
    {
        // Given
        var limiter = GlobalLimiter(new RateLimitConfig());

        // When
        var admitted = Enumerable.Range(0, 200).Count(_ => Admits(limiter, TokenRequest("authorization_code")));

        // Then
        Assert.AreEqual(200, admitted);
    }

    // Why: a refresh returns the next refresh token, so a client in a loop could refresh forever. The ceiling is what
    // stops it, and it is its own: the client's budget for anything else is untouched by it.
    [TestMethod]
    public void Refreshes_SpendTheirOwnCeiling_AndNotTheClientsBudget()
    {
        // Given
        var limiter = GlobalLimiter(new RateLimitConfig { Refresh = new RateLimitWindow { PermitLimit = 50 } });

        // When
        var admitted = Enumerable.Range(0, 51).Count(_ => Admits(limiter, TokenRequest("refresh_token")));

        // Then
        Assert.AreEqual(50, admitted);
        Assert.IsTrue(Admits(limiter, TokenRequest("client_credentials")));
    }

    // Why: the MCP server exchanges the token of everybody whose AI tool is connected, through one client and from one
    // address. On the client's budget of 30 a minute, the 31st person to ask something would be refused.
    [TestMethod]
    public void Exchanges_SpendTheirOwnCeiling()
    {
        // Given
        var limiter = GlobalLimiter(new RateLimitConfig { Refresh = new RateLimitWindow { PermitLimit = 50 } });

        // When
        var admitted = Enumerable.Range(0, 51).Count(_ => Admits(limiter, TokenRequest(TokenExchange)));

        // Then
        Assert.AreEqual(50, admitted);
        Assert.IsTrue(Admits(limiter, TokenRequest("refresh_token")));
    }

    // Why: the budget a guessing run spends naming one client is the one this change must leave in force for every
    // grant that redeems nothing Identity issued.
    [TestMethod]
    public void AMachinesTokenRequests_StillSpendTheClientsBudget()
    {
        // Given
        var limiter = GlobalLimiter(new RateLimitConfig());

        // When
        var admitted = Enumerable.Range(0, 31)
            .Count(attempt => Admits(limiter, TokenRequest("client_credentials", address: $"198.51.100.{attempt + 1}")));

        // Then
        Assert.AreEqual(30, admitted);
    }

    // Why: a code exchange presents the client's secret, so leaving its successes unmetered must not leave a guessing
    // run unmetered too. Its failures spend the client's budget, wherever they come from.
    [TestMethod]
    [DataRow("authorization_code")]
    [DataRow("refresh_token")]
    [DataRow(TokenExchange)]
    public async Task FailedRedemptions_SpendTheClientsBudget(string grant)
    {
        // Given
        using var failures = new RedemptionFailureLimiting(new RateLimitConfig(), NullLogger<RedemptionFailureLimiting>.Instance);
        var answered = 0;

        // When
        for (var attempt = 0; attempt < 31; attempt++)
        {
            var request = TokenRequest(grant, address: $"192.0.2.{attempt + 1}");
            await failures.InvokeAsync(request, context =>
            {
                answered++;
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            });
        }

        var refused = TokenRequest(grant, address: "192.0.2.200");
        await failures.InvokeAsync(refused, _ => Task.CompletedTask);

        // Then
        Assert.AreEqual(30, answered);
        Assert.AreEqual(StatusCodes.Status429TooManyRequests, refused.Response.StatusCode);
    }

    [TestMethod]
    public async Task SucceedingRedemptions_SpendNothing()
    {
        // Given
        using var failures = new RedemptionFailureLimiting(new RateLimitConfig(), NullLogger<RedemptionFailureLimiting>.Instance);
        var answered = 0;

        // When
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await failures.InvokeAsync(TokenRequest(attempt % 2 == 0 ? "authorization_code" : "refresh_token"), context =>
            {
                answered++;
                context.Response.StatusCode = StatusCodes.Status200OK;
                return Task.CompletedTask;
            });
        }

        // Then
        Assert.AreEqual(100, answered);
    }

    // ── Fixtures ──

    private static PartitionedRateLimiter<HttpContext> GlobalLimiter(RateLimitConfig limits)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIdentityRateLimiting(new IdentityServerConfig { Identity = { RateLimit = limits } });

        return services.BuildServiceProvider().GetRequiredService<IOptions<RateLimiterOptions>>().Value.GlobalLimiter!;
    }

    private static bool Admits(PartitionedRateLimiter<HttpContext> limiter, HttpContext request)
    {
        using var lease = limiter.AttemptAcquire(request);
        return lease.IsAcquired;
    }

    /// <summary>A token request as the startup filter leaves it: its form already read.</summary>
    private static HttpContext TokenRequest(string grant, string client = Portal, string address = "198.51.100.7")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/connect/token";
        context.Request.ContentType = "application/x-www-form-urlencoded";
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);
        context.Features.Set<IFormFeature>(new FormFeature(new FormCollection(new Dictionary<string, StringValues>
        {
            ["grant_type"] = grant,
            ["client_id"] = client
        })));

        return context;
    }
}
