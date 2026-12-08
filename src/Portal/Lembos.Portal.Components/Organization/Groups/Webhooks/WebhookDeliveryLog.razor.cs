using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using StrawberryShake;

namespace Lembos.Portal.Components.Organization.Groups.Webhooks;

public partial class WebhookDeliveryLog : LembosComponentBase
{
    private const int PageSize = 20;

    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public Guid WebhookId { get; set; }

    private IReadOnlyList<IListWebhookDeliveries_WebhookDeliveriesConnection_Nodes> Deliveries { get; set; } = [];
    private int _total;
    private PageInView _page = PageInView.First;
    private PageLinks _links = PageLinks.None;
    private bool Busy { get; set; } = true;
    private string? Error { get; set; }

    /// <summary>
    /// The delivery whose "Send again" is in flight, so a second click does not ask for it to be sent twice.
    /// </summary>
    private Guid? _sending;

    protected override async Task OnInitializedAsync()
    {
        // Each delivery is announced under its webhook, so following the webhook hears every attempt recorded.
        Follow(WebhookId);
        await Load();
    }

    protected override Task OnActivitySettledAsync() => Load();

    private async Task Load()
    {
        Error = null;

        try
        {
            var result = await Orchestrator.ListWebhookDeliveries.ExecuteAsync(
                WebhookId, _page.FirstOf(PageSize), _page.After, _page.LastOf(PageSize), _page.Before,
                ComponentCancellationToken);

            if (result.IsErrorResult())
            {
                Error = result.Errors[0].Message;
            }
            else
            {
                var deliveries = result.Data?.WebhookDeliveriesConnection;
                Deliveries = deliveries?.Nodes ?? [];
                _total = deliveries?.TotalCount ?? Deliveries.Count;
                _links = PageLinks.From(deliveries?.PageInfo, _total, PageSize);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        Busy = false;
        StateHasChanged();
    }

    private async Task OnPageChanged(PageLink link)
    {
        _page = PageInView.Of(link);
        await Load();
    }

    private async Task SendAgainAsync(IListWebhookDeliveries_WebhookDeliveriesConnection_Nodes delivery)
    {
        if (_sending is not null)
            return;

        _sending = delivery.Id;

        try
        {
            var result = await Orchestrator.RedeliverWebhookDelivery.ExecuteAsync(delivery.Id, ComponentCancellationToken);

            if (MutationOutcome.From(result, data => data.RedeliverWebhookDelivery) is { Succeeded: false } refused)
            {
                Snackbar.Add(refused.Message ?? "The delivery was refused.", Severity.Error);
                return;
            }

            Snackbar.Add($"{WebhookEvents.Short(delivery.EventType)} is on its way again, under the same id.", Severity.Success);
            await Load();
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _sending = null;
        }
    }

    private static string Answer(int? statusCode) => statusCode is { } code ? $"answered {code}" : "no answer yet";

    private static string Attempts(int attempts) => attempts switch
    {
        0 => "not tried yet",
        1 => "1 attempt",
        _ => $"{attempts} attempts"
    };
}
