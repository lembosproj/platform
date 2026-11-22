using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using StrawberryShake;

namespace Lembos.Portal.Components.Organization.Groups.Webhooks;

public partial class EntityWebhooks : LembosComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    /// <summary>
    /// The type of entity the page shows: <see cref="EntityTypes.Environments"/>, <see cref="EntityTypes.Components"/>
    /// or <see cref="EntityTypes.Resources"/>.
    /// </summary>
    [Parameter, EditorRequired] public EntityType Of { get; set; } = null!;

    [Parameter, EditorRequired] public Guid Id { get; set; }

    private IReadOnlyList<IGetWebhooksFor_WebhooksFor> Webhooks { get; set; } = [];

    private IReadOnlyList<IWebhookEventTypeFields> Catalog { get; set; } = [];

    private string? Error { get; set; }

    /// <summary>
    /// The entity the tiles were read for, so the same card, drawn for another entity, reads that entity's tiles.
    /// </summary>
    private Guid? _loadedFor;

    protected override async Task OnParametersSetAsync()
    {
        if (_loadedFor != Id)
            await Load();
    }

    private async Task Load()
    {
        _loadedFor = Id;
        Error = null;

        try
        {
            var result = await Orchestrator.GetWebhooksFor.ExecuteAsync(Of.TypeName, Id, ComponentCancellationToken);

            if (result.IsErrorResult())
            {
                Error = result.Errors[0].Message;
                return;
            }

            Webhooks = result.Data?.WebhooksFor ?? [];
            Catalog = result.Data?.WebhookEventTypes ?? [];
        }
        catch (OperationCanceledException)
        {
            return;
        }
    }

    /// <summary>
    /// Which of this entity's events the webhook is sent, by family, as its group's tab shows them. For example "All
    /// checks · Workflow groups: failed".
    /// </summary>
    private string Summary(IGetWebhooksFor_WebhooksFor webhook) =>
        string.Join(" · ", WebhookEvents.ByFamily(webhook.EventTypes, Catalog).Select(family => family.Label));
}
