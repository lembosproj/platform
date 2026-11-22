using System.Security.Cryptography;
using Lembos.Platform.Worker.Workflows.Webhooks.Infrastructure;

namespace Lembos.Platform.Worker.Tests.Workflows.Webhooks;

/// <summary>A sender wired to a stand-in endpoint, signing with keys and a clock the test chooses.</summary>
internal static class StandInSender
{
    public static readonly DateTimeOffset At = new(2026, 10, 31, 12, 0, 0, TimeSpan.Zero);

    public static string NewKey() => $"whsec_{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}";

    public static WebhookRequest Request() =>
        new(Guid.CreateVersion7(), "https://hooks.example.org/lembos", Guid.CreateVersion7().ToString("N"),
            """{"specversion":"1.0","type":"dev.lembos.workflow.group.failed","data":{"reason":"Plan failed — «quota»"}}""");

    public static WebhookSender To(HttpMessageHandler endpoint, SigningKeys? keys = null, TimeSpan? timeout = null) =>
        new(new Clients(endpoint, timeout ?? WebhookSender.Timeout), new Keys(keys ?? new SigningKeys(NewKey(), null)), new FixedClock());

    private sealed class Clients(HttpMessageHandler endpoint, TimeSpan timeout) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(endpoint, disposeHandler: false) { Timeout = timeout };
    }

    private sealed class Keys(SigningKeys issued) : IWebhookSigningKeys
    {
        public Task<SigningKeys> IssueAsync(Guid webhookId, string reason, CancellationToken ct) => Task.FromResult(issued);
    }

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => At;
    }
}
