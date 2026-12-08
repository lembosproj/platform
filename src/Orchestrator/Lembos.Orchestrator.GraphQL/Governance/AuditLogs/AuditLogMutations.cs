using DispatchR;
using Lembos.Orchestrator.Application.Governance.AuditLogs;
using Lembos.Orchestrator.GraphQL.Execution;

namespace Lembos.Orchestrator.GraphQL.Governance.AuditLogs;

/// <summary>The audit log's one write: retention removing what is due (ADR003).</summary>
[MutationType]
public static partial class AuditLogMutations
{
    [Operation<RemoveAuditEntriesPastRetentionCommand>]
    public static Task<CountPayload> RemoveAuditEntriesPastRetentionAsync(
        RemoveAuditEntriesPastRetentionCommand input,
        IMediator mediator,
        HostErrorMappings host,
        CancellationToken cancellationToken) =>
        MutationPayload.RunAsync(
            host,
            async () => await mediator.SendAsync<RemoveAuditEntriesPastRetentionCommand, int>(input, cancellationToken),
            CountPayload.Of,
            CountPayload.Refused);
}
