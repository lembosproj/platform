using Lembos.Orchestrator.GraphQL.Client;

namespace Lembos.Portal.Components.Shared.Contract;

/// <summary>
/// What a level of a blueprint version takes and returns, read from the tool that builds the level. That is the
/// version's own tool, or the slot tool for an environment blueprint's slot level.
/// </summary>
/// <remarks>
/// The rows belong to the tool, so there is nothing to filter by level. The level only says which tool. The rows are
/// read through the fragments' own interfaces, because the generator names the types of a shared fragment's lists
/// after whichever query it reads first.
/// </remarks>
public static class LevelContract
{
    /// <summary>
    /// The tool that builds <paramref name="level"/>, or null for a slot level that the version does not build.
    /// </summary>
    /// <param name="level">An <c>EnvironmentLevel</c>, or null for a component's or resource's version.</param>
    public static IBlueprintToolFields? ToolAt(IBlueprintVersionContract contract, string? level) =>
        level == EnvironmentLevels.Slot ? (contract as IEnvironmentBlueprintVersionContract)?.SlotTool : contract.Tool;

    public static IReadOnlyList<IInputDefinitionFields> InputsAt(IBlueprintVersionContract contract, string? level) =>
        ToolAt(contract, level)?.Inputs ?? [];

    public static IReadOnlyList<IOutputDefinitionFields> OutputsAt(IBlueprintVersionContract contract, string? level) =>
        ToolAt(contract, level)?.Outputs ?? [];

    /// <summary>
    /// The levels that the version builds, its own level first. A component's or resource's version has none, so the
    /// list holds only null. An environment blueprint's version has the foundation, and the slot level where it builds
    /// one.
    /// </summary>
    public static IReadOnlyList<string?> LevelsOf(IBlueprintVersionContract contract) => contract switch
    {
        IEnvironmentBlueprintVersionContract { SlotTool: not null } => [EnvironmentLevels.Foundation, EnvironmentLevels.Slot],
        IEnvironmentBlueprintVersionContract => [EnvironmentLevels.Foundation],
        _ => [null]
    };

    /// <summary>
    /// Every output of every level that the version builds, each with its level. The outputs of the version's own level
    /// come first.
    /// </summary>
    public static IEnumerable<(string? Level, IOutputDefinitionFields Output)> EveryOutput(IBlueprintVersionContract contract) =>
        LevelsOf(contract).SelectMany(level => OutputsAt(contract, level).Select(output => (level, output)));
}
