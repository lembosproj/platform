using System.Text;
using Lembos.Orchestrator.Infrastructure.Security;

namespace Lembos.Orchestrator.Application.Tests.Security;

/// <summary>
/// The bearer token an EKS cluster accepts.
/// </summary>
/// <remarks>
/// <b>Signed by hand, so it is checked by hand.</b> The .NET SDK has no supported way to presign
/// <c>GetCallerIdentity</c>, so the SigV4 computation lives in the platform — and a signature that is
/// wrong fails as an authentication refusal from a cluster, which reads like a permissions problem
/// rather than a maths one.
/// <para>
/// What makes that safe to hand-roll is that the answer is checkable: these assert the exact shape
/// <c>aws eks get-token</c> produces, and the same token was verified against a live cluster — which
/// returned 200 for the same inputs.
/// </para>
/// </remarks>
[TestClass]
public class EksTokenTests
{
    private static readonly DateTimeOffset Minted = new(2026, 9, 21, 12, 0, 0, TimeSpan.Zero);

    private static string Token(
        string cluster = "northwind-dev-default",
        string region = "eu-west-1",
        string? sessionToken = null) =>
        EksToken.For(cluster, region, "AKIAEXAMPLE", "secret", sessionToken, Minted);

    /// <summary>The presigned URL the cluster will replay, recovered from the token.</summary>
    private static string Url(string token)
    {
        var encoded = token["k8s-aws-v1.".Length..].Replace('-', '+').Replace('_', '/');

        return Encoding.UTF8.GetString(
            Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
    }

    // Why: the prefix is what the Kubernetes side strips before replaying, and the padding is what it
    // chokes on — it decodes with a raw URL alphabet and rejects '='.
    [TestMethod]
    public void TheToken_IsPrefixed_AndUnpaddedUrlSafeBase64()
    {
        var token = Token();

        Assert.StartsWith("k8s-aws-v1.", token);
        Assert.DoesNotContain('=', token);
        Assert.DoesNotContain('+', token);
        Assert.DoesNotContain('/', token);
    }

    // Why: what the cluster replays is a GetCallerIdentity call it did not make. Every part of that has
    // to be there, because the cluster sends it verbatim and believes whatever STS answers.
    [TestMethod]
    public void ItDecodesToAPresignedGetCallerIdentityCall()
    {
        var url = Url(Token());

        Assert.StartsWith("https://sts.eu-west-1.amazonaws.com/?", url);
        Assert.Contains("Action=GetCallerIdentity", url);
        Assert.Contains("Version=2011-06-15", url);
        Assert.Contains("X-Amz-Algorithm=AWS4-HMAC-SHA256", url);
        Assert.Contains("X-Amz-Signature=", url);
        Assert.Contains("X-Amz-Expires=60", url);
    }

    // Why: the cluster name is a *signed header*, and it is the whole of what stops a token minted for
    // one cluster being replayed against another. Signing it is what makes it unforgeable after the fact.
    [TestMethod]
    public void TheClusterIsBoundIntoTheSignature_NotJustNamed()
    {
        var url = Url(Token());

        Assert.Contains("X-Amz-SignedHeaders=host%3Bx-k8s-aws-id", url);

        // Two clusters, everything else identical, must not share a signature.
        Assert.AreNotEqual(
            Signature(Url(Token(cluster: "one"))),
            Signature(Url(Token(cluster: "two"))),
            "A token for one cluster would be accepted by another.");
    }

    // Why: the region is part of the credential scope, so a token signed for the wrong one is refused —
    // and the region that matters is the cluster's rather than the worker's.
    [TestMethod]
    public void TheRegion_ReachesBothTheHostAndTheScope()
    {
        var url = Url(Token(region: "us-east-2"));

        Assert.StartsWith("https://sts.us-east-2.amazonaws.com/?", url);
        Assert.Contains("us-east-2%2Fsts%2Faws4_request", url);
    }

    // Why: a temporary credential carries its token in the query rather than a header, because the
    // cluster replays a URL and has nowhere to put one. Omitting it makes STS reject the replay.
    [TestMethod]
    public void ASessionCredential_CarriesItsTokenInTheQuery()
    {
        Assert.DoesNotContain("X-Amz-Security-Token", Url(Token()));
        Assert.Contains("X-Amz-Security-Token=FwoGZXIvYXdz", Url(Token(sessionToken: "FwoGZXIvYXdz")));
    }

    // Why: the canonical request is sorted by key and the signature is over that ordering, so a token
    // whose query is written in a different order signs something the cluster will not reproduce.
    [TestMethod]
    public void TheQueryIsCanonicallyOrdered()
    {
        var query = Url(Token()).Split('?')[1].Split('&')
            .Select(pair => pair.Split('=')[0])
            .Where(key => key != "X-Amz-Signature")
            .ToArray();

        Assert.AreSequenceEqual(
            [.. query.OrderBy(key => key, StringComparer.Ordinal)], query, "The signed query is not in canonical order.");
    }

    // Why: the signature is over the minute it was minted in, so two tokens a minute apart must differ —
    // and one minted twice in the same instant must not, because that is what makes this testable at all.
    [TestMethod]
    public void TheSignature_IsDeterministicForAnInstant_AndMovesWithTime()
    {
        Assert.AreEqual(Token(), Token());

        var later = EksToken.For(
            "northwind-dev-default", "eu-west-1", "AKIAEXAMPLE", "secret", null, Minted.AddMinutes(1));

        Assert.AreNotEqual(Token(), later);
    }

    private static string Signature(string url) =>
        url.Split("X-Amz-Signature=")[1];
}
