using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Hosting.Sweeps;
using Lembos.Platform.Worker.Workflows.Webhooks.Infrastructure;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.Webhooks.Hosting;

/// <summary>
/// A group's webhooks: each event signed and sent to its endpoint, the test event that connects one, and the sweep that
/// keeps the delivery log to its age (ADR020).
/// </summary>
/// <remarks>
/// The notifications worker composes it, so webhooks are sent by the same account as notifications, the Notifier.
/// </remarks>
internal static class WebhookRegistration
{
    extension(QueueWorkerContext context)
    {
        public void AddWebhooks()
        {
            var development = context.Builder.Environment.IsDevelopment();

            // Without the host's standard retries: Temporal retries an event on its own schedule, the handler's would
            // send it again within one attempt, and its one circuit breaker for the whole client would let a single
            // endpoint that is down stop every group's webhooks. The guard is the connection itself (see AddressGuard),
            // off on a developer's machine, where the receivers run. EXTEXP0001: removing the defaults is marked for
            // evaluation, and it is the only way to take them off one client while every other keeps them.
#pragma warning disable EXTEXP0001
            context.ServiceCollection.AddHttpClient(WebhookSender.HttpClientName, client =>
                {
                    client.Timeout = WebhookSender.Timeout;
                    // Some receivers' firewalls refuse a request that names no client before the endpoint sees it.
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("Lembos-Webhooks");
                })
                .ConfigurePrimaryHttpMessageHandler(() => new AddressGuard(allowPrivate: development).Handler())
                .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

            context.ServiceCollection.AddTransient<IWebhookSigningKeys, WebhookSigningKeys>();
            context.ServiceCollection.AddTransient<WebhookSender>();

            context.Worker
                .AddWorkflow<DeliverWebhookWorkflow>()
                .AddWorkflow<VerifyWebhookWorkflow>()
                .AddWorkflow<WebhookRetentionWorkflow>()
                .AddScopedActivities<WebhookActivities>()
                .AddScopedActivities<WebhookRetentionActivities>();

            // Handed the queue the worker polls, so the schedule and the worker serving it cannot name different ones.
            var taskQueue = context.Worker.TaskQueue;
            context.ServiceCollection.AddSingleton<IHostedService>(services =>
                ActivatorUtilities.CreateInstance<SweepScheduler>(services, WebhookRetentionWorkflow.Sweep(), taskQueue));
        }
    }
}
