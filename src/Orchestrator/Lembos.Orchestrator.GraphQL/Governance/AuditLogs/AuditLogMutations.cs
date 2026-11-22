using DispatchR;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Governance.AuditLogs;

/// <summary>The audit log's one write: retention removing what is due (ADR003).</summary>
[MutationType]
public static partial class AuditLogMutations
{
    [Operation<RemoveAuditEntriesPastRetentionCommand>]
    public static async Task<int> RemoveAuditEntriesPastRetentionAsync(
        RemoveAuditEntriesPastRetentionCommand input,
        IMediator mediator,
        CancellationToken cancellationToken) =>
        await mediator.SendAsync<RemoveAuditEntriesPastRetentionCommand, int>(input, cancellationToken);
}
