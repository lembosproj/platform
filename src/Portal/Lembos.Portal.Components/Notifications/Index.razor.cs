using Lembos.Components.Icons;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Notifications;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Notifications;

public partial class Index : LembosPageBase, IDisposable
{
    private const int PageSize = 25;
    private const string ShowParam = "show";
    private const string TopicParam = "topic";
    private const string TabParam = "tab";

    private const string UnreadShow = "unread";
    private const string OpenShow = "open";

    /// <summary>The tabs in the order they render. The first is the one that an address without a tab opens.</summary>
    private static readonly IReadOnlyList<string> Tabs = ["list", TabKeys.Settings];

    private static readonly IReadOnlyList<(string Value, string Text)> ShowOptions =
        [(OpenShow, "Needs you"), (UnreadShow, "Unread")];

    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;
    [Inject] private InboxFeed Inbox { get; set; } = null!;

    private IReadOnlyList<INotificationFields> Items { get; set; } = [];
    private int Total { get; set; }
    private bool Busy { get; set; } = true;
    private string? Error { get; set; }
    private bool _marking;

    /// <summary><c>open</c> for what still needs the reader, <c>unread</c>, or null for everything.</summary>
    private string? Show { get; set; }
    private string? Topic { get; set; }
    private PageInView PageInView { get; set; } = PageInView.First;
    private PageLinks Links { get; set; } = PageLinks.None;
    private int TabIndex { get; set; }

    /// <summary>The notification open beside the list, from the address.</summary>
    private Guid? OpenId { get; set; }
    private INotificationFields? Opened { get; set; }
    private bool _openLoading;

    private string ListTitle => Show switch
    {
        OpenShow => "Needs you",
        UnreadShow => "Unread",
        _ => "Notifications"
    };

    private string UnreadTip => Inbox.Unread is > 0 and var unread ? $"{unread} unread" : "Nothing unread";

    private bool IsFiltered => Show is not null || Topic is not null;
    private bool IsEmpty => !Busy && Error is null && Total == 0;

    private string EmptyTitle => IsFiltered ? "Nothing matches" : "Nothing yet";

    private string EmptyDescription =>
        IsFiltered
            ? "No notification matches the current filters."
            : "When a run or a release waits for your approval, or something you answer for fails, it appears here.";

    // No kind and no module: the inbox is the person's own, beside the overview rather than under a module.
    protected override PageDescriptor? Descriptor => null;

    protected override IReadOnlyList<BreadcrumbItem>? Trail =>
        [new BreadcrumbItem("Notifications", href: null, disabled: true, icon: LembosIcons.Ui.Notifications)];

    protected override void OnInitialized()
    {
        base.OnInitialized();
        Inbox.Changed += OnInboxChangedAsync;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        if (firstRender)
            await Inbox.EnsureStartedAsync();
    }

    protected override void OnQueryParamsChanged(QueryParamState query)
    {
        Show = query.Get(ShowParam) switch
        {
            OpenShow => OpenShow,
            UnreadShow => UnreadShow,
            _ => null
        };
        Topic = query.Get(TopicParam) is { Length: > 0 } topic ? topic : null;

        PageInView = PageInView.From(query);
        TabIndex = Math.Max(0, Tabs.ToList().IndexOf(query.Get(TabParam) ?? Tabs[0]));
        OpenId = Guid.TryParse(query.Get(NotificationLinks.OpenParam), out var open) ? open : null;
    }

    protected override async Task OnQueryParamsChangedAsync(QueryParamState query)
    {
        if (Busy || query.WasChanged(ShowParam) || query.WasChanged(TopicParam) || PageInView.WasChanged(query))
            await Load();

        if (query.WasChanged(NotificationLinks.OpenParam) || Opened?.Id != OpenId)
            await OpenAsync();
    }

    private async Task Load()
    {
        Busy = true;
        Error = null;
        StateHasChanged();

        try
        {
            await FetchAsync();
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Busy = false;
        StateHasChanged();
    }

    private async Task FetchAsync()
    {
        var result = await Orchestrator.ListNotifications.ExecuteAsync(
            Show == UnreadShow ? true : null,
            Show == OpenShow ? true : null,
            Topic,
            PageInView.FirstOf(PageSize),
            PageInView.After,
            PageInView.LastOf(PageSize),
            PageInView.Before,
            ComponentCancellationToken);

        if (result.IsErrorResult())
        {
            Error = result.Errors[0].Message;
            return;
        }

        var notifications = result.Data?.NotificationsConnection;
        Items = notifications?.Nodes ?? [];
        Total = notifications?.TotalCount ?? 0;
        Links = PageLinks.From(notifications?.PageInfo, Total, PageSize);
    }

    /// <summary>
    /// Reads the notification that the address names, and marks it read, because opening it is reading it. It comes
    /// from the list when it is on this page, and otherwise from a read of its own.
    /// </summary>
    private async Task OpenAsync()
    {
        if (OpenId is not { } id)
        {
            Opened = null;
            return;
        }

        Opened = Items.FirstOrDefault(item => item.Id == id);

        if (Opened is null)
        {
            _openLoading = true;
            StateHasChanged();

            try
            {
                var result = await Orchestrator.GetNotification.ExecuteAsync(id, ComponentCancellationToken);
                Opened = result.Data?.Notification;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                _openLoading = false;
            }
        }

        if (Opened is { ReadAt: null } unread)
        {
            await MarkAsync(
                () => Orchestrator.MarkNotificationsRead.ExecuteAsync([unread.Id], ComponentCancellationToken),
                data => data.MarkNotificationsRead, data => data.MarkNotificationsRead?.Unread);
        }

        StateHasChanged();
    }

    /// <summary>
    /// Something arrived, was settled or was read elsewhere. Reads the page again without a spinner.
    /// </summary>
    private Task OnInboxChangedAsync() =>
        InvokeAsync(async () =>
        {
            if (Busy)
                return;

            try
            {
                await FetchAsync();

                if (OpenId is { } id && Items.FirstOrDefault(item => item.Id == id) is { } fresh)
                    Opened = fresh;
            }
            catch (OperationCanceledException)
            {
                return;
            }

            StateHasChanged();
        });

    private void OnShowChanged(string? value) => SetFilter(ShowParam, value);

    private void OnTopicChanged(string? value) => SetFilter(TopicParam, value);

    /// <summary>Sets a filter and returns to the first page, whose rows the old page's cursor does not name.</summary>
    private void SetFilter(string key, string? value)
    {
        var parameters = PageInView.ParamsOf(null);
        parameters[key] = value;
        SetQueryParams(parameters);
    }

    private void OnPageChanged(PageLink link) => SetQueryParams(PageInView.ParamsOf(link));

    private void OnTabChanged(int index) => SetQueryParam(TabParam, index <= 0 || index >= Tabs.Count ? null : Tabs[index]);

    private void ClearFilters()
    {
        var parameters = PageInView.ParamsOf(null);
        parameters[ShowParam] = null;
        parameters[TopicParam] = null;
        SetQueryParams(parameters);
    }

    private void CloseDetails() => SetQueryParam(NotificationLinks.OpenParam, null);

    /// <summary>This page with one notification open, keeping the filters and the page the reader is on.</summary>
    private string DetailsHref(Guid id) => Navigation.GetUriWithQueryParameter(NotificationLinks.OpenParam, id.ToString());

    private static string RowClass(INotificationFields item, bool open) =>
        "inbox-row" + (open ? " inbox-row-open" : null) + (item.ReadAt is null ? " inbox-row-unread" : null);

    private static string TopicText(string topic) => NotificationTopics.Singular(topic);

    /// <summary>
    /// The action that leads on, named for what it opens: the drift check or the check that found something, its
    /// placements, the release, the workflow, a version, or the thing itself.
    /// </summary>
    internal static string OpenLabel(INotificationFields notification) => notification switch
    {
        { Topic: NotificationTopics.InstanceDrifted, Opens.WorkflowId: not null } => "Open the drift check",
        { Topic: NotificationTopics.CheckFailed, Opens.WorkflowId: not null } => "Open the check",
        { Topic: NotificationTopics.DrainOverdue } => "Open its placements",
        { Opens.ReleaseId: not null } => "Open the release",
        { Opens.WorkflowId: not null } => "Open the workflow",
        { Opens.Version: { } version } => $"Open version {version}",
        _ => $"Open {notification.Opens.Name ?? "it"}"
    };

    // ── Marking ──

    private Task MarkUnreadAsync(INotificationFields item) =>
        MarkAsync(() => Orchestrator.MarkNotificationUnread.ExecuteAsync(item.Id, ComponentCancellationToken), data => data.MarkNotificationUnread, data => data.MarkNotificationUnread?.Unread);

    private Task MarkAllReadAsync() =>
        MarkAsync(() => Orchestrator.MarkAllNotificationsRead.ExecuteAsync(ComponentCancellationToken), data => data.MarkAllNotificationsRead, data => data.MarkAllNotificationsRead?.Unread);

    /// <summary>
    /// Sends one mark, then gives the inbox the unread count that the server answered with. The inbox change re-reads
    /// the list through the feed.
    /// </summary>
    private async Task MarkAsync<TData>(
        Func<Task<IOperationResult<TData>>> send, Func<TData, IPayloadErrors> payload, Func<TData, int?> unread)
        where TData : class
    {
        _marking = true;

        try
        {
            var result = await send();

            if (MutationOutcome.From(result, payload) is { Succeeded: false } refused)
            {
                Snackbar.Add(refused.Message ?? "The change was refused.", Severity.Error);
                return;
            }

            await Inbox.SetAsync(unread(result.Data!) ?? 0);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _marking = false;
        }
    }

    void IDisposable.Dispose()
    {
        Inbox.Changed -= OnInboxChangedAsync;
        Dispose();
    }
}
