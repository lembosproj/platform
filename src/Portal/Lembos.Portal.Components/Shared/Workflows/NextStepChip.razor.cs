using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Lembos.Portal.Components.Shared.Workflows;

public partial class NextStepChip
{
    [Parameter, EditorRequired] public INextStepAdviceFields Step { get; set; } = null!;

    /// <inheritdoc cref="NextStepPanel.GroupLabel"/>
    [Parameter] public Func<string, string?>? GroupLabel { get; set; }

    /// <inheritdoc cref="NextStepPanel.Busy"/>
    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnRetry { get; set; }

    [Parameter] public EventCallback<string> OnAdopt { get; set; }

    [Parameter] public EventCallback<string> OnReplace { get; set; }

    /// <inheritdoc cref="NextStepPanel.OnRedeploy"/>
    [Parameter] public EventCallback<IReadOnlyList<string>> OnRedeploy { get; set; }

    private MudMenu? _menu;

    private bool Offered => Step.Action != NextStepAction.None;

    private Task RetryAsync() => CloseThenAsync(() => OnRetry.InvokeAsync());

    private Task AdoptAsync(string address) => CloseThenAsync(() => OnAdopt.InvokeAsync(address));

    private Task ReplaceAsync(string address) => CloseThenAsync(() => OnReplace.InvokeAsync(address));

    private Task RedeployAsync(IReadOnlyList<string> adopt) => CloseThenAsync(() => OnRedeploy.InvokeAsync(adopt));

    /// <summary>Closes first, so a dialog that the page opens, or the run it goes to, is not under the details.</summary>
    private async Task CloseThenAsync(Func<Task> act)
    {
        if (_menu is not null)
            await _menu.CloseMenuAsync();

        await act();
    }
}
