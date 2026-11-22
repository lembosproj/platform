using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Shared.States;

public partial class KeptState
{
    /// <summary>
    /// One instance's state, already read. It is shown as it is, without its address, because the page already shows
    /// it.
    /// </summary>
    [Parameter] public IStateFileFields? File { get; set; }

    /// <summary>
    /// One state address. Null when <see cref="EnvironmentId"/> is set, which reads the states of a slot or of the
    /// foundation instead.
    /// </summary>
    [Parameter] public string? Address { get; set; }

    /// <summary>
    /// With <see cref="SlotName"/>, the slot's states are read. Alone, the environment's foundation's states are read.
    /// </summary>
    [Parameter] public Guid? EnvironmentId { get; set; }

    [Parameter] public string? SlotName { get; set; }

    /// <summary>
    /// Whether each state says what it keeps. It does in a slot's list, where there are several. One instance's state,
    /// or the foundation's state on its own card, is already named by where it is shown.
    /// </summary>
    private bool Labelled => File is null && !(EnvironmentId is not null && SlotName is null);

    /// <summary>Called when a lock on a state that was passed in is released, so the page reads it again.</summary>
    [Parameter] public EventCallback Unlocked { get; set; }
}
