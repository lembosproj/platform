using System.Security.Claims;
using Lembos.Core.Authorization;
using Lembos.ServiceDefaults.Api.Auth;
using Microsoft.Extensions.Caching.Memory;
using OpenIddict.Abstractions;

namespace Lembos.Orchestrator.Api.Tests;

/// <summary>
/// How long an introspected principal is reused, and what is handed back.
/// </summary>
/// <remarks>
/// On the cache rather than through OpenIddict's pipeline: the two handlers do nothing but call these two
/// methods under the pipeline's flags, and the decisions — the lifetime, the expiry cap, the copy — are here.
/// </remarks>
[TestClass]
public class IntrospectionCacheTests
{
    private static IntrospectionCache Cache(TimeSpan lifetime) =>
        new(new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 }),
            new ResourceServerConfig { IntrospectionCacheLifetime = lifetime });

    private static ClaimsPrincipal Principal(DateTimeOffset? expiresAt = null)
    {
        var identity = new ClaimsIdentity([new Claim(OpenIddictConstants.Claims.Subject, "alice")], "test");
        identity.SetClaim(LembosClaims.Permission, "catalog:components:read");

        if (expiresAt is { } at)
            identity.SetExpirationDate(at);

        return new ClaimsPrincipal(identity);
    }

    // Why: the point. A second request carrying the same token within the lifetime is answered without Identity.
    [TestMethod]
    public void WithinTheLifetime_TheSameTokenIsReused()
    {
        var cache = Cache(TimeSpan.FromSeconds(30));
        cache.Remember("token-a", Principal(DateTimeOffset.UtcNow.AddMinutes(5)), new OpenIddictResponse());

        Assert.IsTrue(cache.TryReuse("token-a", out var principal, out _));
        Assert.AreEqual("alice", principal.GetClaim(OpenIddictConstants.Claims.Subject));
        Assert.IsFalse(cache.TryReuse("token-b", out _, out _), "A different token was answered from another's entry.");
    }

    // Why: the cache must not outlive the token. OpenIddict's lifetime check runs only on the path that asked
    // Identity, so an entry kept past the token's expiry would be a principal nobody vouches for any more.
    [TestMethod]
    public void AnExpiredToken_IsNotRemembered()
    {
        var cache = Cache(TimeSpan.FromSeconds(30));
        cache.Remember("token-a", Principal(DateTimeOffset.UtcNow.AddSeconds(-1)), new OpenIddictResponse());

        Assert.IsFalse(cache.TryReuse("token-a", out _, out _));
    }

    // Why: zero is the old behaviour, and the one a deployment picks when a revocation must be immediate.
    [TestMethod]
    public void AZeroLifetime_SwitchesTheCacheOff()
    {
        var cache = Cache(TimeSpan.Zero);
        cache.Remember("token-a", Principal(DateTimeOffset.UtcNow.AddMinutes(5)), new OpenIddictResponse());

        Assert.IsFalse(cache.Enabled);
        Assert.IsFalse(cache.TryReuse("token-a", out _, out _));
    }

    // Why: the principal the stack builds a request's User from is mutable. Handing out the stored instance
    // would let a claims transformation on one request write into every later one — and ClaimsPrincipal.Clone
    // hands out exactly that, sharing the identities, which is what this caught the first time it ran.
    [TestMethod]
    public void AReusedPrincipal_IsACopy()
    {
        var cache = Cache(TimeSpan.FromSeconds(30));
        cache.Remember("token-a", Principal(DateTimeOffset.UtcNow.AddMinutes(5)), new OpenIddictResponse());

        Assert.IsTrue(cache.TryReuse("token-a", out var first, out _));
        ((ClaimsIdentity)first.Identity!).AddClaim(new Claim(LembosClaims.Permission, "organization:roles:manage"));

        Assert.IsTrue(cache.TryReuse("token-a", out var second, out _));
        Assert.IsFalse(second.HasClaim(LembosClaims.Permission, "organization:roles:manage"), "A claim added to one copy reached the next.");
    }

    // Why: a negative lifetime means nothing, and the loader should say so rather than treat it as off.
    [TestMethod]
    public void ANegativeLifetime_IsRefusedByValidation()
    {
        var config = new ResourceServerConfig
        {
            Url = "https://identity.invalid",
            Audience = "orchestrator",
            ClientId = "orchestrator",
            ClientSecret = "s",
            IntrospectionCacheLifetime = TimeSpan.FromSeconds(-1)
        };

        Assert.IsTrue(config.Validate().Any(failure => failure.Contains("IntrospectionCacheLifetime")));
    }
}
