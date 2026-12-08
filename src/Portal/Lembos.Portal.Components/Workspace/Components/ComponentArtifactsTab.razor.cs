using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using StrawberryShake;

namespace Lembos.Portal.Components.Workspace.Components;

public partial class ComponentArtifactsTab
{
    /// <summary>
    /// The tab's chip before the tab is opened. It is read again when the page's <paramref name="revision"/> moves, as
    /// a pipeline's push is announced on the component.
    /// </summary>
    public static TabCounter Counter(IOrchestratorClient orchestrator, Guid componentId, int revision) =>
        new(async cancellationToken =>
        {
            var result = await orchestrator.CountComponentArtifacts.ExecuteAsync(componentId, cancellationToken);
            return result.IsErrorResult() ? null : result.Data?.ArtifactsConnection?.TotalCount;
        }, revision);
}
