using System.Diagnostics;
using System.Net;
using Lembos.Platform.Worker.Tests.Workflows.DirectorySync;
using Lembos.Platform.Worker.Workflows.Webhooks.Infrastructure;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Tests.Workflows.Webhooks;

/// <summary>What an endpoint's answer comes to: sent, tried again later, or refused for good — and what the log says (ADR020).</summary>
[TestClass]
public class WebhookAnswerTests
{
    public TestContext TestContext { get; set; } = null!;

    private Task<int> AnsweredAsync(HttpStatusCode status) =>
        StandInSender.To(new DirectoryApi().On(_ => true, _ => DirectoryApi.Status(status)))
            .SendAsync(StandInSender.Request(), TestContext.CancellationToken);

    // Why: any 2xx is the receiver taking the event; the code is what the delivery log shows it answered.
    [TestMethod]
    [DataRow(HttpStatusCode.OK)]
    [DataRow(HttpStatusCode.Accepted)]
    [DataRow(HttpStatusCode.NoContent)]
    public async Task A2xx_IsSent_WithTheCodeItAnswered(HttpStatusCode status) =>
        Assert.AreEqual((int)status, await AnsweredAsync(status));

    // Why: a timeout, a rate limit or the endpoint's own fault clears on its own. Refused for good, an event would be lost
    // to a receiver that was only restarting.
    [TestMethod]
    [DataRow(HttpStatusCode.RequestTimeout)]
    [DataRow(HttpStatusCode.TooManyRequests)]
    [DataRow(HttpStatusCode.InternalServerError)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task WhatClearsOnItsOwn_IsTriedAgain_CarryingTheCode(HttpStatusCode status)
    {
        var deferred = await Assert.ThrowsExactlyAsync<ApplicationFailureException>(() => AnsweredAsync(status));

        Assert.IsFalse(deferred.NonRetryable);
        Assert.AreEqual(WebhookSender.Deferred, deferred.ErrorType);
        Assert.AreEqual(((int?)status, deferred.Message), WebhookSender.Unsent(deferred));
    }

    // Why: gone, not allowed, the wrong address — every attempt is answered the same. A day of retries would only delay
    // the log saying what to fix, in words that name the answer.
    [TestMethod]
    [DataRow(HttpStatusCode.NotFound, "The endpoint answered 404 Not Found.")]
    [DataRow(HttpStatusCode.Unauthorized, "The endpoint answered 401 Unauthorized.")]
    [DataRow(HttpStatusCode.Gone, "The endpoint answered 410 Gone.")]
    public async Task WhatNoAttemptChanges_IsRefusedAtOnce_SayingWhatWasAnswered(HttpStatusCode status, string said)
    {
        var refused = await Assert.ThrowsExactlyAsync<ApplicationFailureException>(() => AnsweredAsync(status));

        Assert.IsTrue(refused.NonRetryable);
        Assert.AreEqual(WebhookSender.Refused, refused.ErrorType);
        Assert.AreEqual(((int?)status, said), WebhookSender.Unsent(refused));
    }

    // Why: a redirect is not followed — it would take the request where the guard never looked — so the log has to say
    // what to do instead, or a moved endpoint reads as a broken one.
    [TestMethod]
    public async Task ARedirect_IsRefused_AskingForTheAddressItMovedTo()
    {
        var refused = await Assert.ThrowsExactlyAsync<ApplicationFailureException>(
            () => AnsweredAsync(HttpStatusCode.MovedPermanently));

        Assert.IsTrue(refused.NonRetryable);
        Assert.Contains("give the address it moved to", refused.Message);
    }

    // Why: the handler wraps the guard's refusal as it would a socket's error; left wrapped, a private address would be
    // retried for a day as an endpoint that could not be reached.
    [TestMethod]
    public async Task TheGuardsRefusal_IsRefusedForGood_NotRetriedAsUnreachable()
    {
        var guard = new ApplicationFailureException(
            "10.0.0.5 is a private address: a webhook is only sent to an endpoint on the public internet.",
            errorType: WebhookSender.Refused, nonRetryable: true);
        var endpoint = new DirectoryApi().On(_ => true, _ => throw new HttpRequestException("connect failed", guard));

        var refused = await Assert.ThrowsExactlyAsync<ApplicationFailureException>(
            () => StandInSender.To(endpoint).SendAsync(StandInSender.Request(), TestContext.CancellationToken));

        Assert.AreSame(guard, refused);
        Assert.AreEqual(((int?)null, guard.Message), WebhookSender.Unsent(refused));
    }

    // Why: the client's own timeout surfaces as a cancellation, which Temporal would otherwise take for the activity being
    // cancelled — and the log would say nothing a person could act on.
    [TestMethod]
    public async Task NoAnswer_IsTriedAgain_SayingHowLongItWaited()
    {
        var unanswered = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => StandInSender.To(new Unanswering(), timeout: TimeSpan.FromMilliseconds(50))
                .SendAsync(StandInSender.Request(), TestContext.CancellationToken));

        Assert.AreEqual("No answer from the endpoint within 30 seconds.", unanswered.Message);
    }

    // Why: when the day runs out between attempts, Temporal hands the workflow a timeout with the last attempt beneath
    // it. Read from the top, the log would say only that time ran out, and not what the endpoint last answered.
    [TestMethod]
    public void AFailureBeneathATimeout_IsWhatTheLogSays()
    {
        var lastAttempt = new ApplicationFailureException(
            "The endpoint answered 503 Service Unavailable.", errorType: WebhookSender.Deferred, details: [503]);

        Assert.AreEqual(
            ((int?)503, lastAttempt.Message),
            WebhookSender.Unsent(new InvalidOperationException("activity ScheduleToClose timeout", lastAttempt)));
    }

    private sealed class Unanswering : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new UnreachableException();
        }
    }
}
