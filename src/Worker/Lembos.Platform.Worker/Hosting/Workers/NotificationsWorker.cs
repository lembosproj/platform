using Lembos.Core.Authorization;
using Lembos.Core.Execution;
using Lembos.Platform.Worker.Configuration;
using Lembos.Platform.Worker.Workflows.Notifications.Hosting;
using Lembos.Platform.Worker.Workflows.Webhooks.Hosting;

namespace Lembos.Platform.Worker.Hosting.Workers;

/// <summary>
/// Sends what the Orchestrator owes beyond the inbox: a notification to each destination that wants it, the code that
/// connects a group's address (ADR019), and each event a group's webhook is owed (ADR020).
/// </summary>
/// <remarks>
/// Runs as the Notifier. Its permissions read what is owed, record how each send went, issue a connection code or a
/// webhook's signing key, and clear the webhook log past its age, so a bug here can only tell somebody something.
/// Every send is started by a trigger the Orchestrator wrote. The one schedule sweeps the webhook log.
/// </remarks>
internal sealed class NotificationsWorker(WorkerConfiguration config) : IQueueWorker
{
    public string TaskQueue => PlatformWorkflows.NotificationsQueue;

    public BuiltInServiceAccount ServiceAccount => BuiltInServiceAccounts.Notifier;

    public void Register(QueueWorkerContext context)
    {
        context.AddNotifications(config.Mail, config.Notifications);
        context.AddWebhooks();
    }
}
