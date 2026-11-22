using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using Lembos.Portal.Components.Shared.Contract;
using Microsoft.AspNetCore.Components;

namespace Lembos.Portal.Components.Platform.Environments;

public partial class EnvironmentLevelContract : ComponentBase
{
    /// <summary>The blueprint version the environment is built from.</summary>
    [Parameter, EditorRequired] public IBlueprintVersionContract Contract { get; set; } = null!;

    /// <summary>What this level resolved to; null where the version does not declare the slot.</summary>
    [Parameter] public IEnvironmentLevelValues? Values { get; set; }

    /// <summary>The slot whose slot level this shows; null for the foundation, which every slot shares.</summary>
    [Parameter] public string? SlotName { get; set; }

    /// <summary>What the version in force supplies to this level.</summary>
    [Parameter] public IReadOnlyList<IInputValueFields>? Supplied { get; set; }

    private string Level => SlotName is null ? EnvironmentLevels.Foundation : EnvironmentLevels.Slot;

    private IReadOnlyList<IInputDefinitionFields> Inputs => LevelContract.InputsAt(Contract, Level);

    /// <summary>
    /// The foundation always takes inputs. A slot takes inputs only where the blueprint has a slot level.
    /// </summary>
    private bool HasInputs => SlotName is null || Contract is IEnvironmentBlueprintVersionContract { SlotTool: not null };

    /// <summary>
    /// The foundation's outputs that this slot publishes its own value for, as the server resolved them.
    /// </summary>
    private IReadOnlySet<string> OverriddenHere =>
        (Values?.Outputs ?? []).Where(output => output.OverridesFoundation)
            .Select(output => output.Name).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The level's own outputs. For a slot, they are followed by the foundation's outputs that the slot publishes its
    /// own value for.
    /// </summary>
    private IReadOnlyList<IOutputDefinitionFields> Outputs =>
    [
        .. LevelContract.OutputsAt(Contract, Level),
        .. SlotName is null
            ? []
            : LevelContract.OutputsAt(Contract, EnvironmentLevels.Foundation).Where(output => OverriddenHere.Contains(output.Name))
    ];

    private IReadOnlyDictionary<string, string?>? OutputValues =>
        Values?.Outputs.ToDictionary(output => output.Name, output => output.Json, StringComparer.Ordinal);

    private IReadOnlySet<string>? SensitiveOutputs =>
        Values?.Outputs.Where(output => output.Sensitive).Select(output => output.Name).ToHashSet(StringComparer.Ordinal);
}
