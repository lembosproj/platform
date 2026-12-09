using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Notifications.Dialogs;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Notifications;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Notifications;

public partial class NotificationSettingsTab : LembosComponentBase
{
    // Distinct from the page's keys: the page declares none, and a tab's must not collide with a later one's.
    private const string AddEmailDialog = "add-group-email";
    private const string AddSlackDialog = "add-group-slack";
    private const string AddTeamsDialog = "add-group-teams";
    private const string ChangeMyTopicsDialog = "change-my-topics";
    private const string ConnectDialog = "connect-destination";
    private const string EditDialog = "edit-destination";
    private const string RemoveDialog = "remove-destination";

    /// <summary>
    /// The sheets of one of the reader's own chats. Each sheet has a key that names the chat, so a link opens that
    /// chat's sheet.
    /// </summary>
    private sealed record ChatSheets(string Connect, string EnterCode, string Remove);

    private static readonly IReadOnlyDictionary<string, ChatSheets> MyChatSheets = new Dictionary<string, ChatSheets>
    {
        [NotificationChannels.Slack] = new("connect-my-slack", "enter-my-slack-code", "remove-my-slack"),
        [NotificationChannels.Teams] = new("connect-my-teams", "enter-my-teams-code", "remove-my-teams")
    };

    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    private INotificationSettingsFields? Settings { get; set; }
    private bool Busy { get; set; } = true;
    private string? Error { get; set; }

    private IEnumerable<IGroupNotificationSettingsFields> Groups => Settings?.Groups ?? [];

    private IEnumerable<INotificationDestinationFields> Destinations => Groups.SelectMany(group => group.Destinations);

    /// <summary>
    /// The reader's own Slack and Teams chats that the installation offers, in the order the Orchestrator lists them.
    /// </summary>
    private IEnumerable<IPersonalChannelFields> MyChats =>
        (Settings?.Personal ?? []).Where(channel => NotificationChannels.IsChat(channel.Channel));

    private IPersonalChannelFields? Mine(string channel) =>
        Settings?.Personal.FirstOrDefault(mine => mine.Channel == channel);

    private string PersonalNote =>
        Settings?.Personal.FirstOrDefault(channel => channel.Channel == NotificationChannels.Email) switch
        {
            null when !MyChats.Any() => "Your inbox is the one channel this installation offers.",
            null => ChatNotes.TrimStart(),
            { IsDefault: true } => "Email goes to your account's address — for now, what waits on your decision." + ChatNotes,
            _ => "Email goes to your account's address." + ChatNotes
        };

    private string ChatNotes => string.Concat(MyChats.Select(ChatNote));

    private static string ChatNote(IPersonalChannelFields chat) => chat.Connection switch
    {
        NotificationDestinations.Connected when chat.Address is { } address =>
            $" {NotificationChannels.Label(chat.Channel)} messages you as {NotificationAddresses.Shown(address)}.",
        NotificationDestinations.Pending =>
            $" {NotificationChannels.Label(chat.Channel)} waits for the code the Lembos app messaged you.",
        _ => $" Connect your {NotificationChannels.Label(chat.Channel)} to choose what it messages you."
    };

    /// <summary>
    /// How a chat's own menu names a change of its address. Slack knows the reader by member id, and Teams by email.
    /// </summary>
    private static string ChangeAddressLabel(string channel) =>
        channel == NotificationChannels.Teams ? "Change email" : "Change member id";

    protected override bool DialogsReady => Settings is not null;

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes
    {
        get
        {
            var routes = new Dictionary<string, DialogRoute>(StringComparer.OrdinalIgnoreCase)
            {
                [AddEmailDialog] = new(PermissionNames.OrganizationGroupsWrite,
                    () => ForSubject(Groups.Where(group => group.CanChange), group => group.GroupId.ToString(),
                        group => AddAsync(group, NotificationChannels.Email))),
                [AddSlackDialog] = new(PermissionNames.OrganizationGroupsWrite,
                    () => ForSubject(Groups.Where(group => group.CanChange), group => group.GroupId.ToString(),
                        group => AddAsync(group, NotificationChannels.Slack))),
                [AddTeamsDialog] = new(PermissionNames.OrganizationGroupsWrite,
                    () => ForSubject(Groups.Where(group => group.CanChange), group => group.GroupId.ToString(),
                        group => AddAsync(group, NotificationChannels.Teams))),
                [ChangeMyTopicsDialog] = new(PermissionNames.OrganizationNotificationsRead,
                    () => ForSubject(
                        (Settings?.Personal ?? []).Where(channel => channel.Connection == NotificationDestinations.Connected),
                        channel => channel.Channel, ChangeMyTopicsAsync)),
                [ConnectDialog] = new(PermissionNames.OrganizationGroupsWrite,
                    () => ForSubject(Destinations, destination => destination.Id.ToString(), ConnectAsync)),
                [EditDialog] = new(PermissionNames.OrganizationGroupsWrite,
                    () => ForSubject(Destinations, destination => destination.Id.ToString(), EditAsync)),
                [RemoveDialog] = new(PermissionNames.OrganizationGroupsWrite,
                    () => ForSubject(Destinations, destination => destination.Id.ToString(), RemoveAsync))
            };

            foreach (var (channel, sheets) in MyChatSheets)
            {
                routes[sheets.Connect] = new DialogRoute(PermissionNames.OrganizationNotificationsRead, () => ConnectMineAsync(channel));
                routes[sheets.EnterCode] = new DialogRoute(PermissionNames.OrganizationNotificationsRead, () => EnterMyCodeAsync(channel));
                routes[sheets.Remove] = new DialogRoute(PermissionNames.OrganizationNotificationsRead, () => RemoveMineAsync(channel));
            }

            return routes;
        }
    }

    protected override async Task OnInitializedAsync()
    {
        // Another member adding or connecting one of the group's addresses moves this tab too.
        await FollowTypeAsync("notification-destination");
        await Load();
    }

    protected override Task OnActivitySettledAsync() => Load();

    private async Task Load()
    {
        Error = null;

        try
        {
            var result = await Orchestrator.GetMyNotificationSettings.ExecuteAsync(ComponentCancellationToken);

            if (result.IsErrorResult())
                Error = result.Errors[0].Message;
            else
                Show(result.Data?.MyNotificationSettings);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Busy = false;
        StateHasChanged();
        await OpenDialogFromUrlAsync();
    }

    private void Show(INotificationSettingsFields? settings)
    {
        Settings = settings;
        FollowRows(Destinations.Select(destination => destination.Id));
    }

    // ── The reader's own ──

    private Task ChangeMyTopicsAsync(IPersonalChannelFields channel) =>
        ShowAsync<ChangeMyTopics>(
            NotificationChannels.IsChat(channel.Channel)
                ? $"Change what {NotificationChannels.Label(channel.Channel)} messages you"
                : "Change what email sends you",
            new DialogParameters<ChangeMyTopics>
            {
                { dialog => dialog.Channel, channel.Channel },
                { dialog => dialog.Topics, channel.Topics }
            });

    /// <remarks>
    /// Slack is asked for the member id it knows the reader by. Teams is asked for an email, which Microsoft Entra
    /// turns into the person. So the Teams sheet starts from the reader's own email rather than from the id that the
    /// last connection stored.
    /// </remarks>
    private Task ConnectMineAsync(string channel) =>
        Mine(channel) switch
        {
            null => Task.CompletedTask,
            { Channel: NotificationChannels.Teams } => ShowAsync<ConnectMyTeams>("Connect your Teams", new DialogParameters<ConnectMyTeams>()),
            { } slack => ShowAsync<ConnectMySlack>("Connect your Slack", new DialogParameters<ConnectMySlack>
            {
                { dialog => dialog.MemberId, (slack.Address as ISlackMemberAddressFields)?.MemberId }
            })
        };

    private Task EnterMyCodeAsync(string channel) =>
        Mine(channel) is not { Connection: NotificationDestinations.Pending } chat
            ? Task.CompletedTask
            : ShowAsync<ConnectDestination>($"Connect your {NotificationChannels.Label(channel)}", new DialogParameters<ConnectDestination>
            {
                { dialog => dialog.Id, Guid.Empty },
                { dialog => dialog.Address, $"your {NotificationChannels.Label(channel)}" },
                { dialog => dialog.CodeExpiresAt, chat.CodeExpiresAt },
                { dialog => dialog.MyChannel, channel }
            });

    private Task RemoveMineAsync(string channel) =>
        Mine(channel) is not { Connection: not NotificationDestinations.None }
            ? Task.CompletedTask
            : ShowAsync<ConfirmDialog>($"Disconnect your {NotificationChannels.Label(channel)}?", new DialogParameters<ConfirmDialog>
            {
                { dialog => dialog.Message, $"Nothing more is messaged to you in {NotificationChannels.Label(channel)}." },
                { dialog => dialog.Consequence, "Your inbox and email stay as they are. Connecting again sends a new code." },
                { dialog => dialog.ConfirmLabel, "Disconnect" },
                { dialog => dialog.SuccessMessage, $"{NotificationChannels.Label(channel)} disconnected." },
                {
                    dialog => dialog.OnConfirm,
                    async () => MutationOutcome.From(await Orchestrator.RemoveMyNotificationChannel.ExecuteAsync(channel), data => data.RemoveMyNotificationChannel)
                }
            });

    private async Task RequestMyCodeAsync(string channel)
    {
        var result = await Orchestrator.RequestMyNotificationCode.ExecuteAsync(channel, ComponentCancellationToken);

        if (MutationOutcome.From(result, data => data.RequestMyNotificationCode) is { Succeeded: false } refused)
        {
            Snackbar.Add(refused.Message ?? "The change was refused.", Severity.Error);
            return;
        }

        Show(result.Data?.RequestMyNotificationCode?.NotificationSettings);
        Snackbar.Add($"A new code is on its way to your {NotificationChannels.Label(channel)}.", Severity.Success);
    }

    // ── A group's ──

    private Task AddAsync(IGroupNotificationSettingsFields group, string channel) =>
        ShowAsync<AddGroupDestination>(
            NotificationChannels.IsChat(channel)
                ? $"Post {group.GroupName}'s notifications in {NotificationChannels.Label(channel)}"
                : $"Send {group.GroupName}'s notifications by email",
            new DialogParameters<AddGroupDestination>
            {
                { dialog => dialog.GroupId, group.GroupId },
                { dialog => dialog.GroupName, group.GroupName },
                { dialog => dialog.Channel, channel }
            });

    private Task ConnectAsync(INotificationDestinationFields destination) =>
        ShowAsync<ConnectDestination>($"Connect {Named(destination)}", new DialogParameters<ConnectDestination>
        {
            { dialog => dialog.Id, destination.Id },
            { dialog => dialog.Address, Named(destination) },
            { dialog => dialog.CodeExpiresAt, destination.CodeExpiresAt }
        });

    private Task EditAsync(INotificationDestinationFields destination) =>
        ShowAsync<EditGroupDestination>($"Change what goes to {Named(destination)}", new DialogParameters<EditGroupDestination>
        {
            { dialog => dialog.Destination, destination }
        });

    private Task RemoveAsync(INotificationDestinationFields destination) =>
        ShowAsync<ConfirmDialog>($"Stop sending to {Named(destination)}?", new DialogParameters<ConfirmDialog>
        {
            { dialog => dialog.Message, $"Notifications stop going to {Named(destination)}." },
            { dialog => dialog.Consequence, "Every member keeps their own inbox and channels. Adding it again sends a new code." },
            { dialog => dialog.ConfirmLabel, "Remove" },
            { dialog => dialog.SuccessMessage, "Address removed." },
            {
                dialog => dialog.OnConfirm,
                async () => MutationOutcome.From(await Orchestrator.RemoveGroupNotificationDestination.ExecuteAsync(destination.Id), data => data.RemoveGroupNotificationDestination)
            }
        });

    private async Task RequestCodeAsync(INotificationDestinationFields destination)
    {
        var result = await Orchestrator.RequestNotificationDestinationCode.ExecuteAsync(destination.Id, ComponentCancellationToken);

        if (MutationOutcome.From(result, data => data.RequestNotificationDestinationCode) is { Succeeded: false } refused)
        {
            Snackbar.Add(refused.Message ?? "The change was refused.", Severity.Error);
            return;
        }

        Show(result.Data?.RequestNotificationDestinationCode?.NotificationSettings);
        Snackbar.Add($"A new code is on its way to {Named(destination)}.", Severity.Success);
    }

    private async Task PauseAsync(INotificationDestinationFields destination, bool paused)
    {
        var result = await Orchestrator.UpdateGroupNotificationDestination.ExecuteAsync(
            new UpdateGroupNotificationDestinationInput
            {
                Id = destination.Id,
                Topics = [.. destination.Topics],
                IncludeSubgroups = destination.IncludeSubgroups,
                Paused = paused
            },
            ComponentCancellationToken);

        if (MutationOutcome.From(result, data => data.UpdateGroupNotificationDestination) is { Succeeded: false } refused)
        {
            Snackbar.Add(refused.Message ?? "The change was refused.", Severity.Error);
            return;
        }

        Show(result.Data?.UpdateGroupNotificationDestination?.NotificationSettings);
        Snackbar.Add(paused ? $"Paused {Named(destination)}." : $"Sending to {Named(destination)} again.", Severity.Success);
    }

    private async Task ShowAsync<TDialog>(string title, DialogParameters parameters) where TDialog : IComponent
    {
        var dialog = await Dialogs.ShowAsync<TDialog>(title, parameters,
            new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true });

        if (await dialog.Result is { Canceled: false })
            await Load();
    }

    private static string Named(INotificationDestinationFields destination) => NotificationAddresses.Shown(destination.Address);

    private static string CodeTip(INotificationDestinationFields destination) =>
        destination.CodeExpiresAt is { } expires
            ? $"A code was sent there; it works until {expires.LocalDateTime:g}. Nothing else is sent until it is entered."
            : "A code is on its way there. Nothing else is sent until it is entered.";
}
