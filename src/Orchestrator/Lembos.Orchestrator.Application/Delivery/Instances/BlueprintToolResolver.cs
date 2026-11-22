using Lembos.Core.Infrastructure;
using Lembos.Orchestrator.Domain.Aggregates.Infrastructure.Blueprints;
using Lembos.Orchestrator.Domain.Exceptions;

namespace Lembos.Orchestrator.Application.Delivery.Instances;

/// <summary>
/// Which tool works at an instance, read from the level of the blueprint version it applies (ADR012).
/// </summary>
/// <remarks>
/// <b>The blueprint's decision, never the subject's.</b> A chart that realises a resource and a module that deploys a
/// component are both ordinary work. The subject says what is being realised, and the level's tool says what realises
/// it.
/// <para>
/// Refused here, at the request, when nothing can run the tool. A refusal at the far end of a workflow would come long
/// after the caller could have picked another version.
/// </para>
/// </remarks>
internal static class BlueprintToolResolver
{
    /// <summary>The tools the execution plane has an executor for.</summary>
    internal static readonly IReadOnlySet<BlueprintToolType> Executable = new HashSet<BlueprintToolType>
    {
        BlueprintToolType.Terraform,
        BlueprintToolType.OpenTofu,
        BlueprintToolType.Helm
    };

    /// <summary>
    /// The type of tool one level of <paramref name="version"/> is applied with: its own, or — for an environment
    /// blueprint's slot level — the one each slot builds. Every level has one, written onto it when it was made.
    /// </summary>
    internal static BlueprintToolType TypeOf(BlueprintVersion version, bool slotLevel = false) =>
        ToolOf(version, slotLevel).Type;

    /// <summary>
    /// That level's tool, with what it says, such as where a module keeps its state. This decides where its work goes
    /// (<see cref="InstanceTargetResolver"/>).
    /// </summary>
    internal static BlueprintTool ToolOf(BlueprintVersion version, bool slotLevel = false)
    {
        var tool = (slotLevel ? version.ToolAt(EnvironmentLevel.Slot) : version.Tool)
            ?? throw new OrchestratorDomainException(
                $"Blueprint version '{version.VersionTag}' has no slot level, so there is nothing for a slot's "
                + "provision to build.");

        if (!Executable.Contains(tool.Type))
        {
            throw new OrchestratorDomainException(
                $"Blueprint version '{version.VersionTag}' is run by {tool.Type}, and the execution plane has no "
                + $"executor for it. Supported: {string.Join(", ", Executable)}.");
        }

        return tool;
    }
}
