using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Organization.Groups.Webhooks.Dialogs;

public partial class ChangeWebhook : ComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Inject] private ISnackbar Snackbar { get; set; } = null!;

    [Parameter, EditorRequired] public IWebhookFields Webhook { get; set; } = null!;

    [Parameter, EditorRequired] public string GroupName { get; set; } = string.Empty;

    /// <summary>Every type a webhook may be sent, as the tab read it.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<IGetWebhookEventTypes_WebhookEventTypes> Catalog { get; set; } = [];

    private WebhookDraft _draft = new();

    protected override void OnInitialized() => _draft = WebhookDraft.Of(Webhook);

    private async Task<MutationOutcome> Submit()
    {
        var moved = _draft.MovesFrom(Webhook.Url);
        var outcome = MutationOutcome.From(await Orchestrator.UpdateGroupWebhook.ExecuteAsync(_draft.ToUpdate(Webhook)), data => data.UpdateGroupWebhook);

        // Said here rather than as the shell's success message, which is read from the last render — before the URL was
        // typed into a field this sheet does not draw itself.
        if (outcome.Succeeded)
            Snackbar.Add(moved ? "Saved. A test event is on its way to the new URL." : "Saved.", Severity.Success);

        return outcome;
    }
}
