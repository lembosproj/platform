using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Environments;

public partial class SlotStatePanel
{
    [Parameter, EditorRequired] public Guid EnvironmentId { get; set; }

    [Parameter, EditorRequired] public string SlotName { get; set; } = string.Empty;

    /// <summary>The slot's state, as its instance keeps it.</summary>
    [Parameter] public SlotStatus? State { get; set; }

    /// <summary>The date by which a drain asked the slot to be empty, where the drain set one.</summary>
    [Parameter] public DateTimeOffset? DrainingUntil { get; set; }

    /// <summary>Why the slot was cordoned or drained, where the person who did it gave a reason.</summary>
    [Parameter] public string? StateReason { get; set; }

    /// <summary>When the slot last changed state; null for one that has always been schedulable.</summary>
    [Parameter] public DateTimeOffset? StateChangedAt { get; set; }

    /// <summary>
    /// Whether the slot is built and live. The state says whether work may land here, but work can land only on a slot
    /// that is built and live.
    /// </summary>
    [Parameter] public bool Stands { get; set; } = true;

    /// <summary>The slots that a release reaches before this one. With none, the slot is in the first round.</summary>
    [Parameter] public IReadOnlyList<string>? DependsOn { get; set; }

    /// <summary>
    /// Whether the environment is production. In production, a drain's destroy waits for somebody to approve it.
    /// </summary>
    [Parameter] public bool IsProduction { get; set; }

    /// <summary>Raised once the state has changed, so the page re-reads the slot.</summary>
    [Parameter] public EventCallback Changed { get; set; }

    /// <summary>
    /// Opens a drain workflow: the one that holds the slot, or the one that the drain sheet just started. The page
    /// reads the slot again as it opens the workflow.
    /// </summary>
    [Parameter] public EventCallback<Guid> OnOpenWorkflow { get; set; }
}
