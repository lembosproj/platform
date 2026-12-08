using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Organization.Groups.Webhooks.Dialogs;

public partial class AddWebhook : ComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public Guid GroupId { get; set; }

    [Parameter, EditorRequired] public string GroupName { get; set; } = string.Empty;

    /// <summary>Every type a webhook may be sent, as the tab read it.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<IGetWebhookEventTypes_WebhookEventTypes> Catalog { get; set; } = [];

    /// <summary>Receives the new webhook's signing key. This is the one time the server answers with it.</summary>
    [Parameter] public Action<IWebhookSigningKeyFields>? Issued { get; set; }

    private readonly WebhookDraft _draft = new();

    private async Task<MutationOutcome> Submit()
    {
        var result = await Orchestrator.AddGroupWebhook.ExecuteAsync(_draft.ToAdd(GroupId));
        var outcome = MutationOutcome.From(result, data => data.AddGroupWebhook);

        if (outcome.Succeeded && result.Data?.AddGroupWebhook?.WebhookSigningKey is { } key)
            Issued?.Invoke(key);

        return outcome;
    }
}
