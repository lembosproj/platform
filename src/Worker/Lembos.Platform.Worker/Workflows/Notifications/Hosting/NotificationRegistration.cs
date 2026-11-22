using Lembos.Platform.Worker.Hosting;
using Lembos.Platform.Worker.Workflows.Notifications.Configuration;
using Lembos.Platform.Worker.Workflows.Notifications.Infrastructure;
using Temporalio.Extensions.Hosting;

namespace Lembos.Platform.Worker.Workflows.Notifications.Hosting;

/// <summary>
/// A notification to each destination that wants it, the code that connects a group's address, and the mail an account
/// is owed (ADR019).
/// </summary>
internal static class NotificationRegistration
{
    extension(QueueWorkerContext context)
    {
        public void AddNotifications(MailConfig mail, NotificationsConfig notifications)
        {
            // The relay is a credential the broker issues for each message, as the Notifier (ADR019): nothing of it is
            // configured here but who mail comes from. A deployment without one is refused by its contract, not here.
            context.ServiceCollection.AddTransient<IMailRelays, MailRelays>();
            context.ServiceCollection.AddTransient(services => new NotificationMail(
                services.GetRequiredService<IMailRelays>(), mail, notifications.PortalUrl));

            // Identity's internal listener, where the account email it owes is read and, once sent, removed. As the
            // Notifier, whose permission reads that and nothing else of an account.
            context.Authenticate(
                context.ServiceCollection.AddHttpClient(
                    AccountMailActivities.IdentityClientName,
                    client => client.BaseAddress = new Uri(context.Services.IdentityInternal)));

            // Slack, as the platform's app: the token is asked of the broker for each call, as the Notifier.
            context.ServiceCollection.AddHttpClient(SlackPoster.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
            context.ServiceCollection.AddTransient<ISlackTokens, SlackTokens>();
            context.ServiceCollection.AddTransient<SlackPoster>();

            // Teams, as the platform's bot: a Connector token the broker mints, kept by one holder for the whole process
            // until shortly before it expires, so each post does not cost a round trip to Entra.
            context.ServiceCollection.AddHttpClient(TeamsPoster.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(30));
            context.ServiceCollection.AddSingleton<ITeamsTokens, TeamsTokens>();
            context.ServiceCollection.AddTransient<TeamsPoster>();

            context.Worker
                .AddWorkflow<DeliverNotificationWorkflow>()
                .AddWorkflow<ConnectNotificationDestinationWorkflow>()
                .AddWorkflow<SettleNotificationDeliveryWorkflow>()
                .AddWorkflow<SettleNotificationDestinationCodeWorkflow>()
                .AddWorkflow<SendAccountMailWorkflow>()
                .AddScopedActivities<NotificationActivities>()
                .AddScopedActivities<AccountMailActivities>();
        }
    }
}
