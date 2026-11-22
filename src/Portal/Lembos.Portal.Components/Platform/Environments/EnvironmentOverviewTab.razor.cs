using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;
using StrawberryShake;

namespace Lembos.Portal.Components.Platform.Environments;

public partial class EnvironmentOverviewTab : ComponentBase
{
    [Inject] private IOrchestratorClient Orchestrator { get; set; } = null!;

    [Parameter, EditorRequired] public EnvironmentStanding Standing { get; set; } = null!;

    /// <summary>Where a version's tag leads, on the page's Versions tab.</summary>
    [Parameter] public Func<string, string>? VersionHref { get; set; }

    private IGetEnvironment_Environment Environment => Standing.Environment;

    private IBlueprintVersionContract? _contract;
    private IGetEnvironmentValues_EnvironmentVersionResolution? _resolution;

    /// <summary>Why the values could not be read, in the server's words. Null while no reading has failed.</summary>
    private string? _error;

    /// <summary>
    /// Whether the reading came back without the blueprint version. The server has answered, so the tab is not still
    /// loading.
    /// </summary>
    private bool _missing;

    /// <summary>
    /// What the readings describe: the version in force and its content. A change to either reads them again.
    /// </summary>
    private (Guid Version, string? Hash)? _readFor;

    protected override async Task OnParametersSetAsync()
    {
        if (Environment.EffectiveVersion is not { } version || _readFor == (version.Id, version.ContentHash))
        {
            return;
        }

        _readFor = (version.Id, version.ContentHash);
        await ReadValuesAsync();
    }

    /// <summary>
    /// Reads the blueprint version's contract and every level's resolution in one document. The tab reads them once
    /// and hands them to the foundation's panels and to each slot's panels, however many slots there are.
    /// </summary>
    private async Task ReadValuesAsync()
    {
        (_contract, _resolution, _error, _missing) = (null, null, null, false);

        if (Environment.EffectiveVersion is not { } version)
            return;

        var blueprintVersionId = version.BlueprintVersionId;

        var result = await Orchestrator.GetEnvironmentValues.ExecuteAsync(blueprintVersionId, Environment.Id, version.Id);

        if (result.IsErrorResult())
        {
            _error = result.Errors[0].Message;
            return;
        }

        _resolution = result.Data?.EnvironmentVersionResolution;
        _contract = result.Data?.BlueprintByVersion?.Versions.FirstOrDefault(candidate => candidate.Id == blueprintVersionId);
        _missing = _contract is null;
    }
}
