using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;
using StrawberryShake;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class DrainOccupants : LembosComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public Guid EnvironmentId { get; set; }

    [Parameter, EditorRequired] public string SlotName { get; set; } = string.Empty;

    /// <summary>
    /// The header of the first column. While a drain waits, the column shows what is still here. Before a drain, it
    /// shows what is deployed here.
    /// </summary>
    [Parameter] public string WhatHeader { get; set; } = "Still here";

    private IGetDrainOccupants_SlotDrainPlan? _plan;
    private string? _error;
    private (Guid, string)? _readFor;

    protected override async Task OnParametersSetAsync()
    {
        if (_readFor == (EnvironmentId, SlotName))
            return;

        _readFor = (EnvironmentId, SlotName);
        await ReadAsync();
    }

    /// <remarks>
    /// Each placement is followed. When one leaves, it is removed from the list as it goes, at the same time as the
    /// step that waits for it is passed.
    /// </remarks>
    protected override Task OnActivitySettledAsync() => ReadAsync();

    private async Task ReadAsync()
    {
        var result = await Orchestrator.GetDrainOccupants.ExecuteAsync(EnvironmentId, SlotName, ComponentCancellationToken);

        if (result.IsErrorResult())
        {
            _error = result.Errors[0].Message;
            return;
        }

        _error = null;
        _plan = result.Data?.SlotDrainPlan;
        FollowRows(_plan?.Occupants.Select(occupant => occupant.WorkloadInstanceId) ?? []);
    }
}
