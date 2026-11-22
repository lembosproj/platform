using DispatchR;
using Lembos.Orchestrator.Application.Automation.Workflows;
using Lembos.Orchestrator.Application.Infrastructure.Blueprints;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Infrastructure.Blueprints;

[ObjectType<SourceInterfaceDto>]
public static partial class SourceInterfaceNode
{
    /// <summary>
    /// Whether a reading was asked for and no inspect has been created for it yet. A reading asked for while another
    /// inspect runs starts when that one ends. While <c>readPending</c> is set, an answer will come from the running
    /// inspect or the waiting one.
    /// </summary>
    [Operation<GetSourceInterfaceInspectWaitingQuery>]
    public static async Task<bool> GetIsInspectWaitingAsync(
        [Parent] SourceInterfaceDto reading,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetSourceInterfaceInspectWaitingQuery, bool>(
            new GetSourceInterfaceInspectWaitingQuery(reading.Id), cancellationToken);

    /// <summary>
    /// How the level's inputs and outputs compare with what this reading found the tool declares. Each is the same,
    /// different, not in the tool, or declared and not taken. Nothing when the reading is not of the level's current
    /// source.
    /// </summary>
    [Operation<GetToolComparisonQuery>]
    public static async Task<ToolComparisonModel> GetComparisonAsync(
        [Parent] SourceInterfaceDto reading,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<GetToolComparisonQuery, ToolComparisonModel>(new GetToolComparisonQuery(reading.Id), cancellationToken);
}
