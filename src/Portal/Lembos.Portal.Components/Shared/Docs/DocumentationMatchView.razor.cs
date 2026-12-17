using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Docs;

public partial class DocumentationMatchView : ComponentBase
{
    [Parameter, EditorRequired] public IDocumentationMatchFields Match { get; set; } = null!;

    /// <summary>Where the match opens: the page at its heading, in the Docs tab it is shown from.</summary>
    [Parameter, EditorRequired] public string? Href { get; set; }

    /// <summary>Whether to name the entities that show the page: across entities yes, in one entity's tab no.</summary>
    [Parameter] public bool ShowSubjects { get; set; }

    /// <summary>Whether it is the one the keyboard is on.</summary>
    [Parameter] public bool Selected { get; set; }

    [Parameter] public string? Id { get; set; }

    /// <summary>What was searched for, which the page each entity link opens then marks.</summary>
    [Parameter] public string? Searched { get; set; }

    /// <summary>Told when a link is followed, so a dialog it is in can close.</summary>
    [Parameter] public EventCallback OnPicked { get; set; }
}
