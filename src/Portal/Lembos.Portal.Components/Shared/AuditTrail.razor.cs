using Lembos.Orchestrator.GraphQL.Client;
using Microsoft.AspNetCore.Components;
using StrawberryShake;

namespace Lembos.Portal.Components.Shared;

public partial class AuditTrail
{
    [Parameter, EditorRequired] public Guid EntityId { get; set; }

    /// <summary>
    /// Set it to widen the trail to everything delivered for the entity: its specs, runs, workflows and runtime
    /// instances. Each of these is an aggregate that writes its own entries. The value is the type as the entity's
    /// reference carries it: <c>component</c>, <c>resource</c>, <c>environment</c>. Null asks for the one entity only.
    /// </summary>
    [Parameter] public string? SubjectType { get; set; }

    /// <summary>The tab's chip before the tab is opened: the trail as it opens, with no filter set.</summary>
    public static TabCounter Counter(IOrchestratorClient orchestrator, Guid entityId, string? subjectType = null) =>
        new(async cancellationToken =>
        {
            var bySubject = subjectType is { Length: > 0 };
            var result = await orchestrator.CountAuditLog.ExecuteAsync(
                entityId: bySubject ? null : entityId,
                subjectType: bySubject ? subjectType : null,
                subjectId: bySubject ? entityId : null,
                cancellationToken);
            return result.IsErrorResult() ? null : result.Data?.AuditLogConnection?.TotalCount;
        });
}
