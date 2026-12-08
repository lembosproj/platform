using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Lembos.Orchestrator.GraphQL.Client.Internal;
using Lembos.Platform.Worker.Hosting;
using Microsoft.AspNetCore.WebUtilities;
using StrawberryShake;
using Temporalio.Exceptions;

namespace Lembos.Platform.Worker.Workflows.Webhooks.Infrastructure;

/// <param name="Url">The webhook's URL when it was read. An answer to its test event is recorded against it.</param>
/// <param name="EventId">Sent as <c>webhook-id</c>, so a receiver can tell a retry from a new event.</param>
/// <param name="Body">The CloudEvent exactly as it is signed and sent, so a retry sends the same bytes.</param>
public sealed record WebhookRequest(Guid WebhookId, string Url, string EventId, string Body);

/// <summary>Sends a group's webhook an event, signed as Standard Webhooks signs one (ADR020).</summary>
/// <remarks>
/// The signing key is fetched inside the sending activity, so it never enters workflow history (ADR018). Every attempt
/// is signed again, because a receiver refuses a timestamp more than a few minutes old.
/// </remarks>
internal sealed class WebhookSender(IHttpClientFactory clients, IWebhookSigningKeys keys, TimeProvider clock)
{
    internal const string HttpClientName = "webhooks";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>The error type of a send that no later attempt will make.</summary>
    public const string Refused = "WebhookRefused";

    /// <summary>The error type of an answer a later attempt may change, such as a timeout or a rate limit.</summary>
    public const string Deferred = "WebhookDeferred";

    /// <returns>The 2xx status the endpoint answered with.</returns>
    /// <exception cref="ApplicationFailureException">
    /// When the endpoint answered anything else, with the status as its one detail, or when no attempt will send it.
    /// </exception>
    public async Task<int> SendAsync(WebhookRequest request, CancellationToken ct)
    {
        var signingKeys = await keys.IssueAsync(request.WebhookId, $"event {request.EventId}", ct);
        var body = Encoding.UTF8.GetBytes(request.Body);
        var timestamp = clock.GetUtcNow().ToUnixTimeSeconds();

        using var message = new HttpRequestMessage(HttpMethod.Post, request.Url)
        {
            Content = new ByteArrayContent(body)
            {
                Headers = { ContentType = new MediaTypeHeaderValue("application/cloudevents+json") }
            }
        };
        message.Headers.Add("webhook-id", request.EventId);
        message.Headers.Add("webhook-timestamp", timestamp.ToString(CultureInfo.InvariantCulture));
        message.Headers.Add("webhook-signature", Signature(signingKeys, request.EventId, timestamp, body));

        using var response = await PostAsync(message, ct);
        var status = (int)response.StatusCode;

        if (response.IsSuccessStatusCode)
            return status;

        // Retried on Temporal's schedule, honouring no Retry-After: the next attempt is the workflow's to time.
        if (status is 408 or 429 or >= 500)
            throw new ApplicationFailureException(Answered(status), errorType: Deferred, details: [status]);

        throw new ApplicationFailureException(
            status is >= 300 and < 400
                ? $"{Answered(status)} Redirects are not followed: give the address it moved to."
                : Answered(status),
            errorType: Refused,
            nonRetryable: true,
            details: [status]);
    }

    /// <summary>
    /// The status the endpoint last answered a failed send with, if it answered, and why the event was not sent.
    /// </summary>
    /// <remarks>
    /// The workflow reads it from the failure Temporal hands back. The attempt's own failure is the first application
    /// failure in the chain. When the day ran out between attempts, it is beneath the timeout.
    /// </remarks>
    internal static (int? StatusCode, string Error) Unsent(Exception failure)
    {
        for (var cause = failure; cause is not null; cause = cause.InnerException)
        {
            if (cause is ApplicationFailureException attempt)
                return (attempt.Details.Count > 0 ? attempt.Details.ElementAt<int>(0) : null, attempt.Message);
        }

        return (null, (failure.InnerException ?? failure).Message);
    }

    /// <summary>
    /// The <c>webhook-signature</c> header: the signature under the current key and, while a rotated key still signs,
    /// one under that key too, so a receiver holding either key can verify.
    /// </summary>
    internal static string Signature(SigningKeys signingKeys, string id, long timestamp, byte[] body) =>
        signingKeys.Retiring is { } retiring
            ? $"{Sign(signingKeys.Current, id, timestamp, body)} {Sign(retiring, id, timestamp, body)}"
            : Sign(signingKeys.Current, id, timestamp, body);

    /// <summary>
    /// Standard Webhooks' <c>v1</c>: HMAC-SHA256 of <c>{id}.{timestamp}.{body}</c> under the key after <c>whsec_</c>.
    /// </summary>
    internal static string Sign(string key, string id, long timestamp, byte[] body)
    {
        byte[] signed = [.. Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{id}.{timestamp}.")), .. body];
        var hash = HMACSHA256.HashData(
            Convert.FromBase64String(key.StartsWith("whsec_", StringComparison.Ordinal) ? key["whsec_".Length..] : key),
            signed);

        return $"v1,{Convert.ToBase64String(hash)}";
    }

    private async Task<HttpResponseMessage> PostAsync(HttpRequestMessage message, CancellationToken ct)
    {
        try
        {
            return await clients.CreateClient(HttpClientName).SendAsync(message, ct);
        }
        catch (HttpRequestException failed) when (failed.InnerException is ApplicationFailureException refused)
        {
            // The address guard's refusal, which the handler wraps as it would a socket's error.
            throw refused;
        }
        catch (HttpRequestException failed)
        {
            // A certificate's problem is said by the inner exception; the outer one only says that there was one.
            var why = failed.InnerException is AuthenticationException tls ? tls.Message : failed.Message;
            throw new InvalidOperationException($"The endpoint could not be reached: {why}", failed);
        }
        catch (TaskCanceledException timedOut) when (timedOut.InnerException is TimeoutException)
        {
            throw new InvalidOperationException(
                $"No answer from the endpoint within {Timeout.TotalSeconds:0} seconds.", timedOut);
        }
    }

    private static string Answered(int status) =>
        ReasonPhrases.GetReasonPhrase(status) is { Length: > 0 } phrase
            ? $"The endpoint answered {status} {phrase}."
            : $"The endpoint answered {status}.";
}

/// <summary>A webhook's signing key for one send, and the key it replaced while that key still signs.</summary>
internal sealed record SigningKeys(string Current, string? Retiring)
{
    // Written as its name alone: a log line or a failure's message that printed the record would publish the keys.
    private bool PrintMembers(StringBuilder builder) => false;
}

/// <summary>A webhook's signing keys, from the Orchestrator's broker, for one send (ADR018, ADR020).</summary>
internal interface IWebhookSigningKeys
{
    /// <param name="reason">What the keys sign, for the entry the broker writes on the credential.</param>
    /// <exception cref="ApplicationFailureException">When the webhook or its key is gone.</exception>
    Task<SigningKeys> IssueAsync(Guid webhookId, string reason, CancellationToken ct);
}

internal sealed class WebhookSigningKeys(IOrchestratorInternalClient orchestrator) : IWebhookSigningKeys
{
    public async Task<SigningKeys> IssueAsync(Guid webhookId, string reason, CancellationToken ct)
    {
        var issued = await orchestrator.IssueWebhookSigningKey.ExecuteAsync(webhookId, reason, ct);

        // Refused by the Orchestrator — the webhook removed, its key gone — retrying finds the same. Not reached at all,
        // it may answer the next attempt.
        if (issued.Refusals(data => data.IssueWebhookSigningKey) is { Count: > 0 } errors && errors.All(error => error.Exception is null))
            throw new ApplicationFailureException(errors[0].Message, errorType: WebhookSender.Refused, nonRetryable: true);

        issued.EnsureNoErrors();

        return issued.Data?.IssueWebhookSigningKey.SigningKeyAccess is { Key: { Length: > 0 } current } access
            ? new SigningKeys(current, access.RetiringKey)
            : throw new ApplicationFailureException(
                "The broker issued no signing key for this webhook.", errorType: WebhookSender.Refused, nonRetryable: true);
    }
}
