using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared.Versions;

public partial class PublishDraftSheet : ComponentBase
{
    [CascadingParameter] private IMudDialogInstance Dialog { get; set; } = null!;

    [Parameter, EditorRequired] public string VersionTag { get; set; } = string.Empty;

    [Parameter, EditorRequired] public Func<Task<MutationOutcome>> Publish { get; set; } = null!;

    /// <summary>What publishing does to this type of version.</summary>
    [Parameter]
    public string Consequence { get; set; } =
        "Content is frozen at publish. Correcting it later means publishing another version.";

    /// <summary>What publishing would change, where the aggregate can say. It is read before publishing.</summary>
    [Parameter] public RenderFragment? Impact { get; set; }

    /// <summary>False while the impact is still being read, so publishing waits until its effect is known.</summary>
    [Parameter] public bool Ready { get; set; } = true;

    /// <summary>A problem the page had while reading the impact, shown where a refusal would be.</summary>
    [Parameter] public string? Problem { get; set; }

    /// <summary>
    /// A second way to publish, where the page has one, such as Publish and rebuild over a torn-down environment. It
    /// becomes the sheet's main act, and publishing alone is offered quietly beside it. Null for none.
    /// </summary>
    [Parameter] public Func<Task<MutationOutcome>>? AlsoPublish { get; set; }

    /// <summary>The second way's button label, such as "Publish and rebuild".</summary>
    [Parameter] public string? AlsoPublishLabel { get; set; }

    /// <summary>Publishing alone's label where a second way leads, such as "Publish without building".</summary>
    [Parameter] public string? QuietPublishLabel { get; set; }

    /// <summary>What the second way says once it is done, in place of "Version '…' is published."</summary>
    [Parameter] public string? AlsoPublishedMessage { get; set; }

    /// <summary>
    /// A class for the sheet itself: <c>sheet-reading</c> for a sheet that is read more than filled in.
    /// </summary>
    [Parameter] public string? Class { get; set; }
}
