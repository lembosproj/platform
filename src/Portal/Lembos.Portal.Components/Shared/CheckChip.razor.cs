using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared;

/// <summary>What a connection check found, as a chip shows it.</summary>
public enum CheckOutcome
{
    /// <summary>No check has run yet.</summary>
    Unknown,

    /// <summary>It found what it looked for.</summary>
    Found,

    /// <summary>The check got an answer, but not the one it hoped for: not found, refused, unreachable.</summary>
    Failed
}

public partial class CheckChip : ComponentBase
{
    /// <summary>What the chip is about. It heads the details, such as "Availability".</summary>
    [Parameter] public string Title { get; set; } = "Check";

    /// <summary>The last answer, in the words of the subject's vocabulary.</summary>
    [Parameter, EditorRequired] public string Status { get; set; } = null!;

    [Parameter] public CheckOutcome Outcome { get; set; }

    [Parameter] public DateTimeOffset? CheckedAt { get; set; }

    [Parameter] public string? Message { get; set; }

    /// <summary>Whether a check has been asked for and has not answered.</summary>
    [Parameter] public bool Pending { get; set; }

    /// <summary>The permission the request-a-check command declares.</summary>
    [Parameter, EditorRequired] public string Permission { get; set; } = null!;

    /// <summary>Asks for a check. When the server refuses, the outcome holds the server's message.</summary>
    [Parameter] public Func<Task<MutationOutcome>>? Request { get; set; }

    /// <summary>Why asking again is not offered. Null means that it is offered.</summary>
    [Parameter] public string? DisabledReason { get; set; }

    /// <summary>What else the details say about this subject's check, such as the digests it resolved.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    private MudMenu? _menu;
    private bool _open;

    /// <summary>
    /// While a check is running, the chip says so instead of repeating the last answer as if it were current.
    /// </summary>
    private string ChipText => Pending ? "Checking…" : Status;

    /// <summary>
    /// Only a failure gets colour, besides the found tick. Unknown has none, because every subject starts there.
    /// </summary>
    private Color ChipColor => Pending
        ? Color.Info
        : Outcome switch
        {
            CheckOutcome.Found => Color.Success,
            CheckOutcome.Failed => Color.Warning,
            _ => Color.Default
        };

    /// <summary>When the check was made, for a reader who hovers instead of opening the details.</summary>
    private string Hint => CheckedAt is { } checkedAt
        ? $"Checked {RelativeTime.Ago(checkedAt)}. Click for details."
        : "Never checked. Click for details.";

    private void OnOpenChanged(bool open) => _open = open;

    private Task CloseAsync() => _menu?.CloseMenuAsync() ?? Task.CompletedTask;
}
