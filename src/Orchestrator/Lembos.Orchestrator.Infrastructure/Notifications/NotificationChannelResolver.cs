using Lembos.Orchestrator.Application.Organization.Notifications;
using Lembos.Orchestrator.Domain.Aggregates.Organization.Notifications;
using Lembos.Orchestrator.Infrastructure.Security;

namespace Lembos.Orchestrator.Infrastructure.Notifications;

/// <summary>Which channels this installation can send notifications through besides the inbox (ADR019).</summary>
/// <remarks>
/// Each channel is offered by the credential that sends it, as the installation marks it. Email needs the relay that
/// sends the platform's mail to be marked for notifications too. Slack needs the app that posts, and Teams the bot. A
/// channel is never a setting of its own, which could offer it while nothing could send it.
/// </remarks>
internal sealed class NotificationChannelResolver(CredentialsConfig credentials) : INotificationChannelResolver
{
    public IReadOnlyList<NotificationChannel> Offered { get; } =
    [
        .. credentials.Installation.Values.Any(credential => credential is { Mail: true, Notifications: true })
            ? [NotificationChannel.Email]
            : Array.Empty<NotificationChannel>(),
        .. credentials.Installation.Values.Any(credential => credential is { Notifications: true, IsSlackApp: true })
            ? [NotificationChannel.Slack]
            : Array.Empty<NotificationChannel>(),
        .. credentials.Installation.Values.Any(credential => credential is { Notifications: true, IsTeamsBot: true })
            ? [NotificationChannel.Teams]
            : Array.Empty<NotificationChannel>()
    ];
}
