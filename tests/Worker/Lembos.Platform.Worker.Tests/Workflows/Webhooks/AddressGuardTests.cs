using System.Net;
using Lembos.Platform.Worker.Workflows.Webhooks.Infrastructure;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Tests.Workflows.Webhooks;

/// <summary>Where a webhook may be sent from inside the installation's network, and where it may not (ADR020).</summary>
/// <remarks>
/// Whoever may change a group chooses where its webhook points, and the Worker sends from beside the Orchestrator,
/// Identity's admin listener and the cloud's metadata endpoint — so an address the guard lets through is one anybody
/// with a group can make the platform post to, signed.
/// </remarks>
[TestClass]
public class AddressGuardTests
{
    private static readonly AddressGuard Guard = new(allowPrivate: false);

    // Why: each of these is inside somebody's network — this pod, the cluster, a VPC, the cloud's metadata endpoint that
    // hands out the node's credentials. One let through is a signed request the platform makes there on a group's say.
    [TestMethod]
    [DataRow("127.0.0.1")]
    [DataRow("10.12.0.4")]
    [DataRow("172.16.0.1")]
    [DataRow("172.31.255.254")]
    [DataRow("192.168.1.10")]
    [DataRow("100.64.0.1")]
    [DataRow("169.254.169.254")]
    [DataRow("0.0.0.0")]
    [DataRow("::1")]
    [DataRow("fc00::")]
    [DataRow("fd12:3456::1")]
    [DataRow("fe80::")]
    [DataRow("::ffff:10.0.0.1")]
    public void AnAddressInsideANetwork_IsRefusedForGood(string address)
    {
        var refused = Assert.ThrowsExactly<ApplicationFailureException>(() => Guard.Allow(address, [IPAddress.Parse(address)]));

        Assert.IsTrue(refused.NonRetryable);
        Assert.AreEqual(WebhookSender.Refused, refused.ErrorType);
        Assert.Contains("public internet", refused.Message);
    }

    // Why: a guard that refused too much would refuse receivers on the edges of the private ranges, and no group could
    // connect one there.
    [TestMethod]
    [DataRow("1.1.1.1")]
    [DataRow("172.32.0.1")]
    [DataRow("100.128.0.1")]
    [DataRow("2606:4700:4700::1111")]
    public void APublicAddress_IsAllowed(string address)
    {
        IPAddress[] resolved = [IPAddress.Parse(address)];

        Assert.AreSame(resolved, Guard.Allow("hooks.example.org", resolved));
    }

    // Why: a name that answers with a public address and a private one is connected to whichever the socket tries first.
    // Refusing only when every answer is private would let the name pick.
    [TestMethod]
    public void ANameWithOnePrivateAnswer_IsRefused_NamingIt()
    {
        var refused = Assert.ThrowsExactly<ApplicationFailureException>(
            () => Guard.Allow("hooks.example.org", [IPAddress.Parse("1.1.1.1"), IPAddress.Parse("10.0.0.5")]));

        Assert.Contains("hooks.example.org resolves to 10.0.0.5, a private address", refused.Message);
    }

    // Why: on a developer's machine the receiver runs beside the Worker, on localhost; refused there, no webhook could
    // ever connect under the app host.
    [TestMethod]
    [DataRow("127.0.0.1")]
    [DataRow("::1")]
    [DataRow("192.168.1.10")]
    public void InDevelopment_EveryAddressIsAllowed(string address)
    {
        IPAddress[] resolved = [IPAddress.Parse(address)];

        Assert.AreSame(resolved, new AddressGuard(allowPrivate: true).Allow("localhost", resolved));
    }

    // Why: a redirect takes the request where nothing checked, and a proxy decides for itself where it lands; either
    // would make the address check a formality.
    [TestMethod]
    public void TheHandler_FollowsNoRedirect_AndUsesNoProxy()
    {
        using var handler = Guard.Handler();

        Assert.IsFalse(handler.AllowAutoRedirect);
        Assert.IsFalse(handler.UseProxy);
        Assert.IsNotNull(handler.ConnectCallback);
    }
}
