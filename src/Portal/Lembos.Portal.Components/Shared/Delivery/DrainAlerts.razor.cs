using System.Globalization;
using Lembos.Components.Services;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.Delivery;

/// <summary>One placement in a draining slot, as the alerts above a subject's placements show it.</summary>
/// <param name="Place">Where it is: the environment and the slot, such as "northwind/prod · eu-west".</param>
/// <param name="Deadline">When its drain asked for the slot to be empty, if the drain gave a time.</param>
/// <param name="IsOverdue">Whether the deadline has passed with the placement still there, as the server says.</param>
public sealed record DrainingPlacement(Guid Id, string Place, DateTimeOffset? Deadline, bool IsOverdue);

public partial class DrainAlerts : ComponentBase
{
    [Inject] private BrowserTimeProvider Time { get; set; } = null!;

    /// <summary>The subject's placements that are in a draining slot.</summary>
    [Parameter, EditorRequired] public IReadOnlyList<DrainingPlacement> Placements { get; set; } = [];

    private IReadOnlyList<DrainingPlacement> Overdue => [.. Placements.Where(placement => placement.IsOverdue)];

    private IReadOnlyList<DrainingPlacement> Waiting => [.. Placements.Where(placement => !placement.IsOverdue)];

    private string OverdueLine(DrainingPlacement placement) =>
        placement.Deadline is { } due
            ? $"Has to leave {placement.Place}: its drain was due on {Time.ToLocal(due).ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)}."
            : $"Has to leave {placement.Place}: its drain is overdue.";
}
