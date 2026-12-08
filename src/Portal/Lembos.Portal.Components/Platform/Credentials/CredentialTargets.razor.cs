using Lembos.Orchestrator.GraphQL.Client;
using Lembos.Portal.Components.Shared;
using StrawberryShake;

namespace Lembos.Portal.Components.Platform.Credentials;

public partial class CredentialTargets
{
    /// <summary>
    /// The "used by" tab's chip before the tab is opened. It is read again when the page's
    /// <paramref name="revision"/> moves, the one the page gives the tab.
    /// </summary>
    public static TabCounter Counter(IOrchestratorClient orchestrator, Guid credentialId, int revision) =>
        new(async cancellationToken =>
        {
            var result = await orchestrator.CountCredentialTargets.ExecuteAsync(credentialId, cancellationToken);
            return result.IsErrorResult() ? null : result.Data?.ExecutionTargetsConnection?.TotalCount;
        }, revision);
}
