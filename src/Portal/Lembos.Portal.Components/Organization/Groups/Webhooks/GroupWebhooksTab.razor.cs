using Lembos.Core.Authorization;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Organization.Groups.Webhooks.Dialogs;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Organization.Groups.Webhooks;

public partial class GroupWebhooksTab : LembosComponentBase
{
    // Distinct from the group page's own keys, which this tab sits beside.
    private const string AddDialog = "add-webhook";
    private const string ChangeDialog = "change-webhook";
    private const string RemoveDialog = "remove-webhook";

    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Inject] private EditedEntity Edited { get; set; } = null!;

    [Parameter, EditorRequired] public Guid GroupId { get; set; }

    [Parameter, EditorRequired] public string GroupName { get; set; } = string.Empty;

    /// <summary>How many webhooks the tab read, each time it reads them. The count goes on the tab's title.</summary>
    [Parameter] public EventCallback<int> CountChanged { get; set; }

    private IReadOnlyList<IWebhookFields> Webhooks { get; set; } = [];

    /// <summary>
    /// Every type a webhook may be sent. It is read once, because it changes only with the platform's version.
    /// </summary>
    private IReadOnlyList<IGetWebhookEventTypes_WebhookEventTypes> Catalog { get; set; } = [];

    private bool Busy { get; set; } = true;
    private string? Error { get; set; }

    /// <summary>
    /// The group the rows were read for, so the same tab, drawn for another group, reads that group's rows.
    /// </summary>
    private Guid? _loadedFor;

    /// <summary>
    /// The webhook open beside the list, by id, as the URL names it. Null when only the list is shown.
    /// </summary>
    private string? _selected;

    private IWebhookFields? Open =>
        Guid.TryParse(_selected, out var id) ? Webhooks.FirstOrDefault(webhook => webhook.Id == id) : null;

    protected override bool DialogsReady => !Busy && Error is null;

    protected override IReadOnlyDictionary<string, DialogRoute> DialogRoutes =>
        new Dictionary<string, DialogRoute>(StringComparer.OrdinalIgnoreCase)
        {
            [AddDialog] = new(PermissionNames.OrganizationGroupsWrite, AddAsync),
            [ChangeDialog] = new(PermissionNames.OrganizationGroupsWrite,
                () => ForSubject(Webhooks, webhook => webhook.Id.ToString(), ChangeAsync)),
            [RemoveDialog] = new(PermissionNames.OrganizationGroupsWrite,
                () => ForSubject(Webhooks, webhook => webhook.Id.ToString(), RemoveAsync))
        };

    /// <remarks>
    /// Follows the type, to hear when somebody else adds or removes a webhook. The rows themselves are followed as they
    /// are read. A delivery is announced under its webhook, so following each row hears what that webhook is sent. The
    /// tab does not have to follow every delivery that the platform has to send to anybody.
    /// </remarks>
    protected override Task OnInitializedAsync() => FollowTypeAsync("webhook");

    protected override async Task OnParametersSetAsync()
    {
        if (_loadedFor != GroupId)
            await Load();
    }

    protected override Task OnActivitySettledAsync() => Load();

    protected override void OnQueryParamsChanged(QueryParamState query) => _selected = query.Get(WebhookLinks.OpenParam);

    private void Select(string id) => SetQueryParam(WebhookLinks.OpenParam, id);

    private void Close() => RemoveQueryParam(WebhookLinks.OpenParam);

    /// <summary>
    /// Each webhook as the list shows it: its name over its endpoint, what it is sent by family and what it is narrowed
    /// to, when it last sent, and its state as one word.
    /// </summary>
    private IReadOnlyList<SwitchOption<string>> Options =>
    [
        .. Webhooks.Select(webhook => new SwitchOption<string>(
            webhook.Id.ToString(),
            webhook.Name,
            Status: WebhookStates.Of(webhook),
            Notes: webhook.Url,
            Summary: string.Join(" · ", new[]
            {
                string.Join(" · ", WebhookEvents.ByFamily(webhook.EventTypes, Catalog).Select(family => family.Label)),
                webhook.IncludeSubgroups ? null : "this group only",
                WebhookNarrowings.Environments(webhook.Environments),
                WebhookNarrowings.Subjects(webhook.Subjects),
                webhook.LastDeliveredAt is { } sent ? $"last sent {RelativeTime.Ago(sent)}" : null
            }.Where(part => part is { Length: > 0 }))))
    ];

    private async Task Load()
    {
        _loadedFor = GroupId;
        Error = null;

        try
        {
            var catalog = Catalog.Count > 0 ? null : Orchestrator.GetWebhookEventTypes.ExecuteAsync(ComponentCancellationToken);
            var webhooks = await Orchestrator.GetGroupWebhooks.ExecuteAsync(GroupId, ComponentCancellationToken);
            string? catalogError = null;

            if (catalog is not null)
            {
                var read = await catalog;

                if (read.IsErrorResult())
                    catalogError = read.Errors[0].Message;
                else
                    Catalog = read.Data?.WebhookEventTypes ?? [];
            }

            // The webhooks' own refusal first: a reader outside the group's chain is told that, not that the catalog failed.
            if (webhooks.IsErrorResult())
                Error = webhooks.Errors[0].Message;
            else if (catalogError is not null)
                Error = catalogError;
            else
            {
                Show(webhooks.Data?.GroupWebhooks ?? []);
                await CountChanged.InvokeAsync(Webhooks.Count);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Busy = false;
        StateHasChanged();
        await OpenDialogFromUrlAsync();
    }

    private void Show(IReadOnlyList<IWebhookFields> webhooks)
    {
        Webhooks = webhooks;
        FollowRows(webhooks.Select(webhook => webhook.Id));

        foreach (var webhook in webhooks)
            Shows(webhook.Id, webhook.Audit.ConcurrencyToken);
    }

    /// <summary>
    /// Puts a row the server answered with in place of the one on screen, rather than reading them all again.
    /// </summary>
    private void Replace(IWebhookFields? updated)
    {
        if (updated is null)
            return;

        Webhooks = [.. Webhooks.Select(webhook => webhook.Id == updated.Id ? updated : webhook)];
        Shows(updated.Id, updated.Audit.ConcurrencyToken);
        StateHasChanged();
    }

    // ── Sheets ──

    /// <summary>
    /// Shows the form, then the key the server answered with, then reloads. The key sheet has to come between the form
    /// and the reload, because it is the only time the key can be read.
    /// </summary>
    private async Task AddAsync()
    {
        IWebhookSigningKeyFields? issued = null;

        var dialog = await Dialogs.ShowAsync<AddWebhook>($"Add a webhook to {GroupName}", new DialogParameters<AddWebhook>
        {
            { form => form.GroupId, GroupId },
            { form => form.GroupName, GroupName },
            { form => form.Catalog, Catalog },
            { form => form.Issued, key => issued = key }
        }, Sheet);

        if (await dialog.Result is not { Canceled: false })
            return;

        if (issued is { } key)
            await ShowKeyAsync("The new webhook's signing key", key);

        await Load();
    }

    private async Task ChangeAsync(IWebhookFields webhook)
    {
        // Noted as what the open sheet edits, so the sheet says so when somebody else saves the webhook first.
        using var editing = Edited.Open(webhook.Id, webhook.Audit.ConcurrencyToken);

        await ShowAsync<ChangeWebhook>($"Change {webhook.Name}", new DialogParameters<ChangeWebhook>
        {
            { form => form.Webhook, webhook },
            { form => form.GroupName, GroupName },
            { form => form.Catalog, Catalog }
        });
    }

    private Task RemoveAsync(IWebhookFields webhook) =>
        ShowAsync<ConfirmDialog>($"Remove {webhook.Name}?", new DialogParameters<ConfirmDialog>
        {
            { confirm => confirm.Message, $"Nothing more is posted to {webhook.Url}." },
            {
                confirm => confirm.Consequence,
                "Its signing key is deleted with it, and so is its delivery log. Adding it again makes a new key."
            },
            { confirm => confirm.ConfirmLabel, "Remove" },
            { confirm => confirm.ConfirmColor, Color.Error },
            { confirm => confirm.SuccessMessage, "Webhook removed." },
            {
                confirm => confirm.OnConfirm,
                async () => MutationOutcome.From(await Orchestrator.RemoveGroupWebhook.ExecuteAsync(webhook.Id), data => data.RemoveGroupWebhook)
            }
        });

    // ── Acts without a sheet ──

    private async Task PauseAsync(IWebhookFields webhook, bool paused)
    {
        var (outcome, changed) = paused
            ? Read(await Orchestrator.SuspendGroupWebhook.ExecuteAsync(webhook.Id, ComponentCancellationToken),
                data => data.SuspendGroupWebhook, data => data.SuspendGroupWebhook?.Webhook)
            : Read(await Orchestrator.ResumeGroupWebhook.ExecuteAsync(webhook.Id, ComponentCancellationToken),
                data => data.ResumeGroupWebhook, data => data.ResumeGroupWebhook?.Webhook);

        if (!outcome.Succeeded)
        {
            Snackbar.Add(outcome.Message ?? "The change was refused.", Severity.Error);
            return;
        }

        Replace(changed);

        Snackbar.Add(
            paused ? $"Paused {webhook.Name}: nothing new is sent to it."
            : webhook.Connection == WebhookConnections.Pending ? $"Resumed {webhook.Name}. It still waits for its endpoint to accept the test event."
            : $"{webhook.Name} is sent its events again.",
            Severity.Success);
    }

    private static (MutationOutcome Outcome, IWebhookFields? Webhook) Read<TData>(
        IOperationResult<TData> result, Func<TData, IPayloadErrors?> payload, Func<TData, IWebhookFields?> webhook)
        where TData : class =>
        (MutationOutcome.From(result, payload), result.Data is { } data ? webhook(data) : null);

    private async Task SendTestEventAsync(IWebhookFields webhook)
    {
        var result = await Orchestrator.SendWebhookTestEvent.ExecuteAsync(webhook.Id, ComponentCancellationToken);

        if (MutationOutcome.From(result, data => data.SendWebhookTestEvent) is { Succeeded: false } refused)
        {
            Snackbar.Add(refused.Message ?? "The change was refused.", Severity.Error);
            return;
        }

        Replace(result.Data?.SendWebhookTestEvent?.Webhook);
        Snackbar.Add($"A test event is on its way to {webhook.Url}.", Severity.Success);
    }

    // ── Helpers ──

    private static DialogOptions Sheet => new() { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = true };

    private async Task ShowAsync<TDialog>(string title, DialogParameters parameters) where TDialog : IComponent
    {
        var dialog = await Dialogs.ShowAsync<TDialog>(title, parameters, Sheet);

        if (await dialog.Result is { Canceled: false })
            await Load();
    }

    /// <summary>
    /// Shows the key until the reader says they have it. The sheet has no close button and ignores a click on the
    /// backdrop, because a sheet closed by a stray click is a key that nobody can read again.
    /// </summary>
    private async Task ShowKeyAsync(string title, IWebhookSigningKeyFields key)
    {
        var shown = await Dialogs.ShowAsync<WebhookSigningKey>(title, new DialogParameters<WebhookSigningKey>
        {
            { sheet => sheet.Key, key }
        }, new DialogOptions { MaxWidth = MaxWidth.Small, FullWidth = true, CloseButton = false, BackdropClick = false });

        await shown.Result;
    }

    /// <summary>
    /// Its status as a sentence under its name: why nothing is sent, or since when its endpoint has accepted what is
    /// sent.
    /// </summary>
    private static string StateNote(IWebhookFields webhook) => webhook switch
    {
        { IsPaused: true, Connection: WebhookConnections.Pending } =>
            "Paused, and its endpoint has not accepted the test event yet. Nothing is sent to it until both change.",
        { IsPaused: true } => "Paused: nothing new is sent to it until it is resumed.",
        { Connection: WebhookConnections.Pending, ConnectionMessage.Length: > 0 } =>
            "Its endpoint did not accept the signed test event. Nothing else is sent until it does — fix the endpoint, then send another.",
        { Connection: WebhookConnections.Pending } =>
            "A signed test event is on its way there. Nothing else is sent until its endpoint accepts it.",
        { ConnectedAt: { } connected } => $"Its endpoint accepted the test event {RelativeTime.Ago(connected)}.",
        _ => "Its endpoint accepted the test event."
    };
}
