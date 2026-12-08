using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Blueprints.Dialogs;

public partial class ChangeBlueprintToolType : ComponentBase
{
    private const string ToolField = "Tool";
    private const string GeneralField = "";

    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public Guid Id { get; set; }

    [Parameter] public BlueprintToolType? CurrentTool { get; set; }

    private string _tool = Tools.Terraform;

    // The client's enum names are the wire's words (Terraform, OpenTofu, Helm), which are what the select offers.
    protected override void OnInitialized() =>
        _tool = CurrentTool?.ToString() ?? Tools.Terraform;

    private async Task<MutationOutcome> Submit()
    {
        var result = await Orchestrator.ChangeBlueprintToolType.ExecuteAsync(
            new ChangeBlueprintToolTypeInput { Id = Id, ToolType = _tool });

        return MutationOutcome.From(result, data => data.ChangeBlueprintToolType);
    }
}
