using Lembos.Core.Execution;
using Lembos.Platform.Worker.Tests.Hosting;
using Lembos.Platform.Worker.Workflows.Webhooks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Tests.Workflows.Webhooks;

/// <summary>That what the Orchestrator's webhook triggers name is served where they send it (ADR020).</summary>
[TestClass]
public sealed class WebhookQueueTests
{
    // Why: the Orchestrator writes each trigger by workflow name and queue, and nothing fails when no worker serves them —
    // the delivery stays pending in the log, and the webhook waits for its endpoint for ever.
    [TestMethod]
    public void TheSendsAndTheSweep_AreServedOnTheNotificationsQueue_AsTheNotifier()
    {
        using var factory = new PlatformWorkerFactory();

        var options = factory.Services.GetRequiredService<IOptionsMonitor<TemporalWorkerServiceOptions>>()
            .Get(new TemporalWorkerServiceOptionsBuilder(PlatformWorkflows.NotificationsQueue, new ServiceCollection())
                .ConfigureOptions().Name);

        Assert.Contains(definition => definition.Name == PlatformWorkflows.DeliverWebhook, options.Workflows);
        Assert.Contains(definition => definition.Name == PlatformWorkflows.VerifyWebhook, options.Workflows);
        Assert.Contains(definition => definition.Name == nameof(WebhookRetentionWorkflow), options.Workflows);
        Assert.Contains(definition => definition.Name == WebhookActivityNames.Send, options.Activities);
        Assert.Contains(definition => definition.Name == WebhookRetentionActivities.Remove, options.Activities);
    }
}
