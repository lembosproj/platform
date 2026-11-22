using System.Net;
using System.Security.Cryptography;
using System.Text;
using Lembos.Platform.Worker.Tests.Workflows.DirectorySync;
using Lembos.Platform.Worker.Workflows.Webhooks.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Workflows.Webhooks;

/// <summary>What a webhook's request is signed with, and that the signature is over what was sent (ADR020).</summary>
/// <remarks>
/// A receiver verifies with a Standard Webhooks library it did not write, so the only signature worth sending is one
/// that library accepts — and it is checked against the bytes and headers that arrived, never against the sender's idea
/// of them.
/// </remarks>
[TestClass]
public class WebhookSigningTests
{
    public TestContext TestContext { get; set; } = null!;

    /// <summary>What reached the endpoint: the headers it was signed under, and the body as bytes.</summary>
    private sealed record Arrived(string Id, string Timestamp, string Signature, string? ContentType, byte[] Body);

    private async Task<Arrived> SendAsync(WebhookRequest request, SigningKeys keys)
    {
        Arrived? arrived = null;
        var endpoint = new DirectoryApi().On(_ => true, message =>
        {
            using var body = new MemoryStream();
            message.Content!.ReadAsStream().CopyTo(body);
            arrived = new Arrived(
                message.Headers.GetValues("webhook-id").Single(),
                message.Headers.GetValues("webhook-timestamp").Single(),
                message.Headers.GetValues("webhook-signature").Single(),
                message.Content.Headers.ContentType?.MediaType,
                body.ToArray());
            return DirectoryApi.Status(HttpStatusCode.NoContent);
        });

        await StandInSender.To(endpoint, keys).SendAsync(request, TestContext.CancellationToken);

        return arrived!;
    }

    /// <summary>Standard Webhooks' <c>v1</c>, computed here from the spec rather than through the sender.</summary>
    private static string Expected(string key, Arrived arrived)
    {
        byte[] signed = [.. Encoding.UTF8.GetBytes($"{arrived.Id}.{arrived.Timestamp}."), .. arrived.Body];

        return $"v1,{Convert.ToBase64String(HMACSHA256.HashData(Convert.FromBase64String(key["whsec_".Length..]), signed))}";
    }

    // Why: the spec's own example is what every receiver's library is tested against. A signature that is merely
    // self-consistent — the key's prefix left on, a separator missing — verifies here and nowhere else.
    [TestMethod]
    public void TheSpecsPublishedExample_IsSignedAsTheSpecSays() =>
        Assert.AreEqual(
            "v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=",
            WebhookSender.Sign(
                "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw", "msg_p5jXN8AQM9LWM0D4loKWxJek", 1614265330,
                Encoding.UTF8.GetBytes("""{"test": 2432232314}""")));

    // Why: a receiver verifies the bytes it received. A body re-serialised, re-encoded or sent under another id than the
    // one signed fails every verification, and the receiver drops the event as forged.
    [TestMethod]
    public async Task WhatWasSent_VerifiesUnderTheKey_AsTheOrchestratorWroteIt()
    {
        var key = StandInSender.NewKey();
        var request = StandInSender.Request();

        var arrived = await SendAsync(request, new SigningKeys(key, null));

        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(request.Body), arrived.Body);
        Assert.AreEqual(request.EventId, arrived.Id);
        Assert.AreEqual($"{StandInSender.At.ToUnixTimeSeconds()}", arrived.Timestamp);
        Assert.AreEqual("application/cloudevents+json", arrived.ContentType);
        Assert.AreEqual(Expected(key, arrived), arrived.Signature);
    }

    // Why: for a day after a rotation the receiver may still hold the old key. Signed under the new one alone, every
    // event in that day is refused by a receiver that has not been updated yet.
    [TestMethod]
    public async Task WhileAKeyRetires_BothSign_TheCurrentFirst()
    {
        var (current, retiring) = (StandInSender.NewKey(), StandInSender.NewKey());

        var arrived = await SendAsync(StandInSender.Request(), new SigningKeys(current, retiring));

        Assert.AreEqual($"{Expected(current, arrived)} {Expected(retiring, arrived)}", arrived.Signature);
    }

    // Why: a failure's message and a log line print what they are handed; a key in either is published.
    [TestMethod]
    public void TheKeys_AreNeverWrittenOut()
    {
        var key = StandInSender.NewKey();

        Assert.DoesNotContain(key["whsec_".Length..], new SigningKeys(key, key).ToString());
    }
}
