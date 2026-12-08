using Lembos.Components.Services;
using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;
using StrawberryShake;

namespace Lembos.Portal.Components.Platform.Environments.Dialogs;

public partial class DrainSlotDialog : ComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Inject] private BrowserTimeProvider Time { get; set; } = null!;

    [Parameter, EditorRequired] public Guid EnvironmentId { get; set; }

    [Parameter, EditorRequired] public string SlotName { get; set; } = "";

    /// <summary>
    /// Whether this is the slot's Tear down: a drain that does not keep the slot, confirmed by typing the slot's name.
    /// </summary>
    [Parameter] public bool TearsDown { get; set; }

    /// <summary>
    /// Whether the environment is production. In production, the destroy waits for somebody to approve it.
    /// </summary>
    [Parameter] public bool IsProduction { get; set; }

    /// <summary>The deadline in force, so that a move of the deadline starts from it.</summary>
    [Parameter] public DateTimeOffset? Current { get; set; }

    /// <summary>The reason in force for a slot already draining, so moving the deadline keeps it.</summary>
    [Parameter] public string? CurrentReason { get; set; }

    /// <summary>
    /// Receives the id of the drain workflow that the sheet made, so the page can open it. It is not called when only
    /// the deadline moves.
    /// </summary>
    [Parameter] public Action<Guid>? OnMade { get; set; }

    /// <summary>The drain that already holds the slot, where there is one.</summary>
    /// <param name="KeepsSlot">
    /// Whether the drain keeps the slot once it is empty. Null where this could not be read.
    /// </param>
    private sealed record Holder(Guid WorkflowId, bool? KeepsSlot);

    private const string ReasonField = "Reason";

    /// <summary>The longest reason the server takes.</summary>
    private const int MaxReasonLength = 500;

    private bool _loaded;

    /// <summary>How many placements are in the slot now. Null where the plan could not be read.</summary>
    private int? _standing;

    /// <summary>
    /// Whether something in the slot waits for a decision that only its owner can make, so the drain would wait too.
    /// </summary>
    private bool _blocked;

    private Holder? _holder;

    /// <summary>
    /// Whether a new drain keeps the slot once it is empty. It is unchecked by default, so the slot is torn down.
    /// </summary>
    private bool _keep;

    private DateTime? _date;
    private string? _reason;
    private string? _typed;

    /// <summary>Whether sending only sets or moves the deadline of the drain that holds the slot already.</summary>
    private bool MovesDeadline => _holder is not null && !RefusesTeardown;

    /// <summary>
    /// Whether the slot's Tear down cannot be sent: a drain that keeps the slot holds it, and sending again would only
    /// move that drain's deadline.
    /// </summary>
    private bool RefusesTeardown => TearsDown && _holder is { KeepsSlot: true };

    /// <summary>Whether a new drain tears the slot down once it is empty.</summary>
    private bool NewDrainTearsDown => TearsDown || !_keep;

    private bool CanSubmit =>
        _loaded
        && !RefusesTeardown
        && (!MovesDeadline || _date is not null)
        && (!TearsDown || MovesDeadline || _typed == SlotName);

    private string DeadlineHelp =>
        (MovesDeadline ? "" : "Optional. ")
        + "A notice to the owners of what stands here. Past it nothing is removed: their placements are marked overdue "
        + "until they leave.";

    private string ConfirmLabel => MovesDeadline ? "Save deadline" : TearsDown ? "Tear down" : "Drain";

    private string SuccessMessage =>
        MovesDeadline ? $"'{SlotName}' has its deadline."
        : NewDrainTearsDown ? $"'{SlotName}' is draining. It is torn down once it is empty."
        : $"'{SlotName}' is draining. It is kept once it is empty.";

    protected override async Task OnInitializedAsync()
    {
        _date = Current is { } current ? Time.ToLocal(current).Date : null;
        _reason = CurrentReason;

        // A failed read says nothing about the slot rather than blocking: the server decides, and says why in its words.
        var plan = await Orchestrator.GetSlotDrainPlan.ExecuteAsync(EnvironmentId, SlotName);

        if (!plan.IsErrorResult() && plan.Data?.SlotDrainPlan is { } read)
        {
            _standing = read.Occupants.Count;
            _blocked = read.IsBlocked;

            if (read.DrainWorkflowId is { } holding)
            {
                var drain = await Orchestrator.GetDrainWorkflow.ExecuteAsync(holding, null);
                _holder = new Holder(holding, (drain.Data?.DrainWorkflow as IDrainWorkflowFields)?.KeepsSlot);
            }
        }

        _loaded = true;
    }

    private async Task<MutationOutcome> Submit()
    {
        var result = await Orchestrator.DrainSlot.ExecuteAsync(new DrainSlotInput
        {
            Id = EnvironmentId,
            SlotName = SlotName,
            Deadline = Deadline(),
            Reason = string.IsNullOrWhiteSpace(_reason) ? null : _reason.Trim(),
            // Sent again while a drain holds the slot, only the deadline moves; what it keeps is that drain's.
            KeepSlot = _holder?.KeepsSlot ?? !NewDrainTearsDown
        });

        if (_holder is null && result.Data?.DrainSlot?.Workflow?.Id is { } made)
            OnMade?.Invoke(made);

        return MutationOutcome.From(result, data => data.DrainSlot);
    }

    /// <summary>
    /// The end of the chosen day in the reader's time zone, because "by the 1st" leaves the whole of the 1st to the
    /// owners.
    /// </summary>
    private DateTimeOffset? Deadline()
    {
        if (_date is not { } date)
            return null;

        var endOfDay = date.Date.AddDays(1);
        return new DateTimeOffset(endOfDay, Time.LocalTimeZone.GetUtcOffset(endOfDay));
    }

    private static string Placements(int count) =>
        count == 1 ? "One placement stands here now." : $"{count} placements stand here now.";
}
