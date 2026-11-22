using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Organization.Groups.Webhooks;

public partial class WebhookForm : ComponentBase
{
    // The commands' own property names, which is how the server keys a refusal to the field that caused it.
    private const string NameField = "Name";
    private const string UrlField = "Url";
    private const string EventTypesField = "EventTypes";

    /// <summary>What the sheet sends. The form edits it in place.</summary>
    [Parameter, EditorRequired] public WebhookDraft Draft { get; set; } = null!;

    /// <summary>Every type a webhook may be sent, as the tab read it.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<IGetWebhookEventTypes_WebhookEventTypes> Catalog { get; set; } = [];

    /// <summary>
    /// The group the webhook belongs to. The webhook may be narrowed to this group's environments and catalogue.
    /// </summary>
    [Parameter, EditorRequired] public Guid GroupId { get; set; }

    [Parameter, EditorRequired] public string GroupName { get; set; } = string.Empty;

    /// <summary>What the server refused in the sheet's last attempt, by field.</summary>
    [Parameter] public IReadOnlyDictionary<string, string[]>? Errors { get; set; }

    /// <summary>The URL the webhook posts to now. Null for a webhook that is being added.</summary>
    [Parameter] public string? OriginalUrl { get; set; }

    private bool Adding => OriginalUrl is null;
}
